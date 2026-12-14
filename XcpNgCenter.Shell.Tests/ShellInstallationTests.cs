using System.Runtime.InteropServices;
using XcpNgCenter.Shell.Services;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

public sealed class ShellInstallationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "xcpng-installation-test-" + Guid.NewGuid().ToString("N"));

    public ShellInstallationTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void PortableFolderKeepsItsExistingUpdatePath()
    {
        Assert.Null(ShellInstallation.GetUpdateInstructions(_root));
        ShellInstallation.EnsurePortable(_root);
    }

    [Theory]
    [InlineData("msi", "Windows Installer")]
    [InlineData("deb", "Debian packages")]
    [InlineData("rpm", "RPM packages")]
    public void ManagedFoldersExplainHowToUpgrade(string package, string expected)
    {
        WriteMarker("{\"schemaVersion\":1,\"packageType\":\"" + package + "\"}");
        Assert.Contains(expected, ShellInstallation.GetUpdateInstructions(_root));
        Assert.Throws<InvalidOperationException>(() => ShellInstallation.EnsurePortable(_root));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"schemaVersion\":\"one\",\"packageType\":\"msi\"}")]
    [InlineData("{\"schemaVersion\":2,\"packageType\":\"msi\"}")]
    [InlineData("{\"schemaVersion\":1,\"packageType\":\"future-format\"}")]
    public void InvalidMarkersDoNotEnablePortableUpdates(string marker)
    {
        WriteMarker(marker);
        Assert.NotNull(ShellInstallation.GetUpdateInstructions(_root));
        Assert.Throws<InvalidOperationException>(() => ShellInstallation.EnsurePortable(_root));
    }

    [Fact]
    public void OversizedMarkerIsNotReadAsPortable()
    {
        WriteMarker(new string(' ', 4097));
        Assert.NotNull(ShellInstallation.GetUpdateInstructions(_root));
    }

    [Fact]
    public void ApplyHelperDoesNotReplaceManagedFilesOrCreateBackup()
    {
        WriteMarker("{\"schemaVersion\":1,\"packageType\":\"msi\"}");
        var existing = Path.Combine(_root, "installed.txt");
        File.WriteAllText(existing, "package-owned file");
        var backup = Path.Combine(_root, "backup");
        Assert.Throws<InvalidOperationException>(() => ShellUpdateInstaller.ApplyPayload(
            Path.Combine(_root, "payload"), _root, backup));
        Assert.Equal("package-owned file", File.ReadAllText(existing));
        Assert.False(Directory.Exists(backup));
    }

    [Theory]
    [InlineData("msi", true)]
    [InlineData("deb", false)]
    [InlineData("rpm", false)]
    public async Task WritableAndElevatedPackageInstallsStillRejectPortableUpdates(string package, bool windows)
    {
        WriteMarker("{\"schemaVersion\":1,\"packageType\":\"" + package + "\"}");
        var executable = Path.Combine(_root, windows ? "XcpNgCenter.Shell.exe" : "XcpNgCenter.Shell");
        File.WriteAllText(executable, "installed application");
        var installer = new ShellUpdateInstaller(_root, executable, windows, !windows, Architecture.X64,
            Path.Combine(_root, "cache"), _ => true, () => true);
        Assert.False(installer.CanInstallInPlace(out var reason));
        Assert.Contains("managed", reason);
        var version = new Version(2026, 12, 14, 1);
        var asset = new ShellUpdateAsset("update.zip", "https://github.com/Narehood/xenadmin/releases/download/v2026.12.14.1/update.zip", 1, "sha256:" + new string('a', 64));
        var offer = new ShellUpdateOffer(version, "v2026.12.14.1", "Update", "https://github.com/Narehood/xenadmin/releases", null, asset);
        Assert.Null(installer.TryGetPreparedUpdate(offer));
        await Assert.ThrowsAsync<InvalidOperationException>(() => installer.PrepareAsync(offer,
            cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => installer.StartApplyHelperAsync(
            new PreparedShellUpdate(version, Path.Combine(_root, "cache"), Path.Combine(_root, "payload"), Path.GetFileName(executable))));
        Assert.Equal("installed application", File.ReadAllText(executable));
    }

    [Fact]
    public void ManagedPayloadCannotConvertAPortableCopyIntoAnInstalledCopy()
    {
        var payload = Path.Combine(_root, "payload");
        var install = Path.Combine(_root, "portable");
        Directory.CreateDirectory(payload);
        Directory.CreateDirectory(install);
        var executable = OperatingSystem.IsWindows() ? "XcpNgCenter.Shell.exe" : "XcpNgCenter.Shell";
        File.WriteAllText(Path.Combine(payload, executable), "new executable");
        File.Copy(typeof(ShellUpdateInstaller).Assembly.Location, Path.Combine(payload, "XcpNgCenter.Shell.dll"));
        File.WriteAllText(Path.Combine(payload, "XcpNgCenter.Shell.runtimeconfig.json"), "{}");
        File.WriteAllText(Path.Combine(payload, ShellInstallation.MarkerFileName), "{}");
        var backup = Path.Combine(_root, "backup");
        var error = Assert.Throws<InvalidDataException>(() => ShellUpdateInstaller.ApplyPayload(payload, install, backup));
        Assert.Equal("Portable update packages cannot contain installation ownership metadata.", error.Message);
        Assert.False(Directory.Exists(backup));
        Assert.False(File.Exists(Path.Combine(install, ShellInstallation.MarkerFileName)));
        File.Delete(Path.Combine(payload, ShellInstallation.MarkerFileName));
        ShellUpdateInstaller.ApplyPayload(payload, install, backup);
        Assert.Equal("new executable", File.ReadAllText(Path.Combine(install, executable)));
    }

    private void WriteMarker(string contents) => File.WriteAllText(Path.Combine(_root, ShellInstallation.MarkerFileName), contents);

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
