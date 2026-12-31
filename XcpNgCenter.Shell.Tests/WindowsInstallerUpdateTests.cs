using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

public sealed class WindowsInstallerUpdateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "shell-msi-update-" + Guid.NewGuid().ToString("N"));
    private readonly Version _version = new(ShellVersionInfo.Current.Major + 1, 1, 1, 2);
    private readonly Dictionary<string, byte[]> _downloads = [];
    private readonly HttpClient _client;
    private readonly ShellUpdateInstaller _installer;
    private readonly ShellUpdateOffer _offer;
    private bool _elevated;

    public WindowsInstallerUpdateTests()
    {
        Directory.CreateDirectory(_root);
        var executable = Path.Combine(_root, "XcpNgCenter.Shell.exe");
        File.WriteAllText(executable, "installed");
        File.WriteAllText(Marker, JsonSerializer.Serialize(new
            { schemaVersion = 1, packageType = "msi", version = ShellVersionInfo.Current.ToString(4) }));
        _client = new HttpClient(new Handler(_downloads));
        _installer = new ShellUpdateInstaller(_root, executable, true, false, Architecture.X64,
            Path.Combine(_root, "cache"), _ => false, () => _elevated, _client);
        var archive = Asset($"XcpNgCenter.Shell-win-x64-{_version}.zip", HelperArchive());
        var setup = Asset($"XcpNgCenter.Shell-Setup-win-x64-{_version}.exe", "trusted setup"u8.ToArray());
        _offer = new ShellUpdateOffer(_version, "v" + _version, "Helium", "", null, archive) { WindowsSetup = setup };
    }

    private string Marker => Path.Combine(_root, ShellInstallation.MarkerFileName);

    [Theory]
    [InlineData(false, "Continue to approval")]
    [InlineData(true, "Restart & install")]
    public async Task ManagedOfferEnablesDownloadThenRestartWithoutReplacingInstalledFiles(bool elevated, string acceptLabel)
    {
        _elevated = elevated;
        var main = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        typeof(MainViewModel).GetField("_updateInstaller", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, _installer);
        var applyOffer = typeof(MainViewModel).GetMethod("ApplyUpdateOffer", BindingFlags.Instance | BindingFlags.NonPublic)!;
        applyOffer.Invoke(main, [_offer with { WindowsSetup = null }]);
        Assert.False(main.ShowUpdateAction);
        Assert.Contains("Open Releases", main.UpdateBannerMessage);
        applyOffer.Invoke(main, [_offer]);
        Assert.True(main.ShowUpdateAction);
        Assert.True(main.DownloadUpdateCommand.CanExecute(null));
        Assert.Contains("Windows Installer", main.UpdateBannerMessage);
        Assert.Equal("Download update", main.UpdateActionLabel);
        await main.DownloadUpdateCommand.ExecuteAsync(null);
        Assert.Equal("Restart & install", main.UpdateActionLabel);
        Assert.Contains("Windows Setup", main.UpdateBannerMessage);
        Assert.False(_installer.CanInstallInPlace(out _));
        Assert.Equal("installed", File.ReadAllText(Path.Combine(_root, "XcpNgCenter.Shell.exe")));

        var prepared = Assert.IsType<PreparedShellUpdate>(_installer.TryGetPreparedUpdate(_offer));
        Assert.True(prepared.UsesWindowsSetup);
        var prompt = main.CreateUpdateRestartRequest(_offer, prepared);
        Assert.Equal(acceptLabel, prompt.AcceptLabel);
        Assert.Contains("Windows Setup", prompt.Message);
        Assert.Equal(!elevated, prompt.Message.Contains("administrator approval"));
        if (elevated) Assert.DoesNotContain("approval", main.UpdateBannerMessage);
        Assert.False(Directory.Exists(prepared.PayloadDirectory));
        Assert.Null(_installer.TryGetPreparedUpdate(_offer with { IsPrerelease = true }));
        Assert.Null(_installer.TryGetPreparedUpdate(_offer with { WindowsSetup = null }));
        Assert.Null(_installer.TryGetPreparedUpdate(_offer with { WindowsSetup = _offer.WindowsSetup! with { Digest = _offer.Asset!.Digest } }));
        File.Delete(Marker);
        Assert.Null(_installer.TryGetPreparedUpdate(_offer));
        Assert.True(_installer.CanInstallUpdate(_offer, out var setup, out _));
        Assert.Null(setup);
    }

    [Fact]
    public async Task PortableCopyIgnoresWindowsSetupEvenWhenAvailable()
    {
        File.Delete(Marker);
        _downloads.Remove(_offer.WindowsSetup!.Name);
        var prepared = await _installer.PrepareAsync(_offer, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(prepared.UsesWindowsSetup);
        Assert.False(File.Exists(Path.Combine(prepared.UpdateRoot, _offer.WindowsSetup.Name)));
    }

    [Fact]
    public void DoesNotElevateAnInstallationInAUserWritableFolder()
    {
        var writable = new ShellUpdateInstaller(_root, Path.Combine(_root, "XcpNgCenter.Shell.exe"), true, false,
            Architecture.X64, Path.Combine(_root, "cache"), _ => true, () => false);
        Assert.False(writable.CanInstallUpdate(_offer, out _, out var reason));
        Assert.Contains("writable", reason);
    }

    [Fact]
    public void ManagedCopyRejectsMissingOrInvalidPackagesAndMismatchedMarkers()
    {
        var setup = _offer.WindowsSetup!;
        Assert.True(_installer.CanInstallUpdate(_offer, out var selected, out _));
        Assert.Equal(setup, selected);
        Assert.False(_installer.CanInstallUpdate(_offer with { Asset = null }, out _, out _));
        Assert.False(_installer.CanInstallUpdate(_offer with { TagName = "wrong" }, out _, out _));
        foreach (var invalid in new ShellUpdateAsset?[] { null, setup with { Digest = null }, setup with { Size = 0 },
            setup with { Name = setup.Name + ".sha256" }, setup with { DownloadUrl = "https://example.org/setup.exe" },
            setup with { Name = "XcpNgCenter.Shell-Setup-win-x64-2026.1.1.1.exe" } })
            Assert.False(_installer.CanInstallUpdate(_offer with { WindowsSetup = invalid }, out _, out _));
        foreach (var invalid in new[] { "{}", "not json", """{"schemaVersion":1,"packageType":"msi"}""",
            """{"schemaVersion":1,"packageType":"msi","version":"1.0.0.0"}""",
            """{"schemaVersion":1,"packageType":"rpm","packageType":"msi","version":"1.0.0.0"}""" })
        {
            File.WriteAllText(Marker, invalid);
            Assert.False(_installer.CanInstallUpdate(_offer, out _, out _));
            Assert.False(_installer.CanInstallInPlace(out _));
        }
    }

    [Fact]
    public async Task CorruptSetupDoesNotLeaveAReadyDownload()
    {
        _downloads[_offer.WindowsSetup!.Name][0] ^= 1;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _installer.PrepareAsync(_offer, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(_installer.TryGetPreparedUpdate(_offer));
        Assert.Empty(Directory.GetFileSystemEntries(_installer.StagingDirectory));
    }

    [Fact]
    public void ElevationStartsInstalledCodeAndSetupRunsOnlyFromPrivateStaging()
    {
        var executable = Path.Combine(_root, OperatingSystem.IsWindows() ? "XcpNgCenter.Shell.exe" : "XcpNgCenter.Shell");
        var launch = Path.Combine(_root, "protected");
        var bootstrap = ShellUpdateInstaller.CreateBootstrapStartInfo(executable, _root, _installer.StagingDirectory,
            launch, _version, 123, elevate: true, allowPrerelease: true, useWindowsSetup: true);
        Assert.Equal(executable, bootstrap.FileName);
        Assert.Equal("runas", bootstrap.Verb);
        Assert.Contains("--windows-setup", bootstrap.ArgumentList);
        Assert.Contains("--allow-beta-release", bootstrap.ArgumentList);
        Assert.DoesNotContain(_offer.WindowsSetup!.Name, bootstrap.ArgumentList);
        var start = ShellUpdateInstaller.WindowsSetupStartInfo(launch, _version);
        Assert.Equal(Path.Combine(launch, _offer.WindowsSetup.Name), start.FileName);
        Assert.Equal(launch, start.WorkingDirectory);
        Assert.False(start.UseShellExecute);
        Assert.Equal("/S", Assert.Single(start.ArgumentList));
        Assert.False(ShellUpdateInstaller.WindowsSetupRequiresReboot(0));
        Assert.True(ShellUpdateInstaller.WindowsSetupRequiresReboot(3010));
        Assert.True(ShellUpdateInstaller.WindowsSetupRequiresReboot(1641));
        Assert.Throws<InvalidOperationException>(() => ShellUpdateInstaller.WindowsSetupRequiresReboot(1));
    }

    private byte[] HelperArchive()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("XcpNgCenter.Shell.exe");
            zip.CreateEntry("XcpNgCenter.Shell.runtimeconfig.json");
            var assembly = new PersistedAssemblyBuilder(new AssemblyName("XcpNgCenter.Shell") { Version = _version }, typeof(object).Assembly);
            assembly.DefineDynamicModule("XcpNgCenter.Shell");
            using var dll = zip.CreateEntry("XcpNgCenter.Shell.dll").Open();
            assembly.Save(dll);
        }
        return buffer.ToArray();
    }

    private ShellUpdateAsset Asset(string name, byte[] contents)
    {
        _downloads[name] = contents;
        return new(name, $"https://github.com/Narehood/xenadmin/releases/download/v{_version}/{name}",
            contents.Length, "sha256:" + Convert.ToHexString(SHA256.HashData(contents)));
    }

    private sealed class Handler(Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(files[request.RequestUri!.Segments[^1]]) });
    }

    public void Dispose()
    {
        _client.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
