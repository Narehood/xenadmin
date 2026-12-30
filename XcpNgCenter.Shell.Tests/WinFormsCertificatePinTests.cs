using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Serialization;
using XenAdmin.Core;
using XenAdmin.Dialogs.Network;
using XenAdmin.Network;
using Xunit;
using Classic = XenAdmin.Properties.Settings;
using Pins = XenAdmin.Settings;
using DialogResult = System.Windows.Forms.DialogResult;

namespace XcpNgCenter.Shell.Tests;

// These tests replace process-wide settings, registry, dialog and pin-cache state.
[CollectionDefinition("WinForms certificate pins", DisableParallelization = true)]
public sealed class WinFormsCertificatePinCollection;

// XenAdmin/Settings.cs, XenAdmin/Properties/Settings.cs and XenAdmin/Network/SSL.cs are compile-linked
// production code. WinFormsCertificateTestStubs.cs replaces only the Windows UI and registry edges.
[Collection("WinForms certificate pins")]
public sealed class WinFormsCertificatePinTests : IDisposable
{
    private const string Host = "synthetic.local";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "classic-pin-tests-" + Guid.NewGuid().ToString("N"));
    private readonly Classic? _previous = Classic.Default;
    private readonly string? _previousPath = Classic.SettingsPath;
    private readonly X509Certificate2 _first = CreateCertificate();
    private readonly X509Certificate2 _replacement = CreateCertificate();

    public WinFormsCertificatePinTests()
    {
        Classic.SettingsPath = _root;
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        Classic.Default = NewSettings();
        XenAdmin.Program.MainWindow = null;
        Registry.SSLCertificateTypes = SSLCertificateTypes.None;
        CertificateChangedDialog.Prompts = UnknownCertificateDialog.Prompts = 0;
        CertificateChangedDialog.Result = UnknownCertificateDialog.Result = DialogResult.Cancel;
    }

    private string SettingsFile => Path.Combine(_root, BrandManager.ProductBrand, BrandManager.BrandConsole, "Settings.xml");

    // Both warnings on: no pin is added or replaced unless a test asks for it.
    private static Classic NewSettings(params string[] pins) =>
        new() { KnownServers = pins, WarnChangedCertificate = true, WarnUnrecognizedCertificate = true };

    private bool Validate(X509Certificate2 certificate, SslPolicyErrors errors = SslPolicyErrors.RemoteCertificateChainErrors,
        string host = "SYNTHETIC.local") => SSL.ValidateServerCertificate(host, certificate, null!, errors);

    private static string Line(X509Certificate2 certificate, string host = Host) => host + " " + certificate.GetCertHashString();

    [Theory]
    [InlineData(SslPolicyErrors.None)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors)]
    public void PinnedHostIsCheckedBeforeOsTrust(SslPolicyErrors errors)
    {
        Classic.Default.KnownServers = [Line(_first)];
        Assert.False(Validate(_replacement, errors));
        Assert.True(Validate(_first, errors));
        Assert.Equal([Line(_first)], Classic.Default.KnownServers);

        Classic.Default.KnownServers = [];
        Assert.Equal(errors == SslPolicyErrors.None, Validate(_first, errors));
        Assert.Empty(Classic.Default.KnownServers);
        Assert.False(SSL.ValidateServerCertificate(Host, null!, null!, errors));
        Assert.False(SSL.ValidateServerCertificate(new object(), _first, null!, errors));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactDuplicateLinesKeepTheFirstPinInsteadOfFailingTheConnection(bool conflicting)
    {
        // The old getter threw ArgumentException here, inside the TLS callback, for every host.
        Classic.Default.KnownServers = [Line(_first), Line(conflicting ? _replacement : _first), Line(_replacement, "other.local")];
        Assert.True(Validate(_first, SslPolicyErrors.None));
        Assert.False(Validate(_replacement, SslPolicyErrors.None));
        Assert.True(Validate(_first, SslPolicyErrors.None, "unpinned.local"));
        Assert.True(Validate(_replacement, host: "OTHER.local"));

        var pins = Pins.KnownServers;
        Assert.Equal(2, pins.Count);
        Assert.Equal(_first.GetCertHashString(), pins[Host]);

        // The next write stores one line per host, in the original order.
        Pins.AddCertificate(_first.GetCertHashString(), "added.local");
        Assert.Equal([Line(_first), Line(_replacement, "other.local"), Line(_first, "added.local")], Classic.Default.KnownServers);
    }

    [Fact]
    public void CaseVariantLinesKeepTheFirstMatchAndItsStoredName()
    {
        Classic.Default.KnownServers = [Line(_first, "SyNtHeTiC.local"), Line(_replacement, "synthetic.LOCAL")];
        Assert.True(Validate(_first));
        Assert.False(Validate(_replacement, SslPolicyErrors.None));
        Assert.Equal(2, Pins.KnownServers.Count);
        Assert.False(Pins.KnownServers.ContainsKey("SYNTHETIC.local"));

        // A silent replacement rewrites the line that matched, under its stored spelling.
        Classic.Default.WarnChangedCertificate = false;
        Assert.True(Validate(_replacement));
        Assert.Equal([Line(_replacement, "SyNtHeTiC.local"), Line(_replacement, "synthetic.LOCAL")], Classic.Default.KnownServers);
        Classic.Default.WarnChangedCertificate = true;
        Assert.False(Validate(_first, SslPolicyErrors.None));
    }

    [Fact]
    public void MalformedLinesAreSkipped()
    {
        Classic.Default.KnownServers = ["no-separator", "too many fields", "", null!, Line(_first)];
        Assert.Equal(new Dictionary<string, string> { [Host] = _first.GetCertHashString() }, Pins.KnownServers);
        Assert.True(Validate(_first));
        Assert.False(Validate(_replacement));
        Assert.True(Validate(_first, SslPolicyErrors.None, "no-separator"));
        Assert.False(Validate(_first, host: "no-separator"));
        Assert.True(Validate(_first, SslPolicyErrors.None, "too"));
    }

    [Fact]
    public void ChangedCertificatePromptsOnEveryMismatchUntilAccepted()
    {
        Classic.Default.KnownServers = [Line(_first)];
        Assert.True(Validate(_first, host: Host));
        XenAdmin.Program.MainWindow = new();

        // A rejection is not remembered, and the pin is left alone.
        Assert.False(Validate(_replacement, SslPolicyErrors.None, Host));
        Assert.False(Validate(_replacement, SslPolicyErrors.None, Host));
        Assert.Equal(2, CertificateChangedDialog.Prompts);
        Assert.Equal([Line(_first)], Classic.Default.KnownServers);

        // Accepting replaces the pin, and the next callback uses it without asking again.
        CertificateChangedDialog.Result = DialogResult.OK;
        Assert.True(Validate(_replacement, host: Host));
        Assert.Equal(3, CertificateChangedDialog.Prompts);
        CertificateChangedDialog.Result = DialogResult.Cancel;
        Assert.True(Validate(_replacement, host: Host));
        Assert.Equal(3, CertificateChangedDialog.Prompts);
        Assert.False(Validate(_first, SslPolicyErrors.None, Host));
        Assert.Equal(4, CertificateChangedDialog.Prompts);

        // Registry policy still forces the prompt when the warning is off.
        Classic.Default.WarnChangedCertificate = false;
        Registry.SSLCertificateTypes = SSLCertificateTypes.Changed;
        Assert.False(Validate(_first, host: Host));
        Assert.Equal(5, CertificateChangedDialog.Prompts);
        Assert.Equal([Line(_replacement)], Classic.Default.KnownServers);
        Assert.Equal(0, UnknownCertificateDialog.Prompts);
    }

    [Fact]
    public void UnknownCertificatePromptAddsAPinThatTheNextCallbackUses()
    {
        XenAdmin.Program.MainWindow = new();
        Assert.False(Validate(_first, host: Host));
        Assert.Empty(Pins.KnownServers);

        UnknownCertificateDialog.Result = DialogResult.OK;
        Assert.True(Validate(_first, host: Host));
        Assert.True(Validate(_first, host: Host));
        Assert.Equal(2, UnknownCertificateDialog.Prompts);

        // The new pin is checked before OS trust.
        Assert.False(Validate(_replacement, SslPolicyErrors.None, Host));
        Assert.Equal(1, CertificateChangedDialog.Prompts);
        Registry.SSLCertificateTypes = SSLCertificateTypes.All;
        Classic.Default.WarnUnrecognizedCertificate = false;
        Assert.True(Validate(_first, host: "second.local"));
        Assert.Equal(3, UnknownCertificateDialog.Prompts);
    }

    [Fact]
    public void SilentReplaceAndAddAreUsedByTheNextCallbackAndSaved()
    {
        Classic.Default.KnownServers = [Line(_first)];
        Assert.True(Validate(_first));
        Classic.Default.WarnChangedCertificate = false;
        Assert.True(Validate(_replacement));
        Assert.Equal([Line(_replacement)], Classic.Default.KnownServers);
        Classic.Default.WarnChangedCertificate = true;
        Assert.True(Validate(_replacement));
        Assert.False(Validate(_first, SslPolicyErrors.None));

        Classic.Default.WarnUnrecognizedCertificate = false;
        Assert.True(Validate(_first, host: "added.local"));
        Classic.Default.WarnUnrecognizedCertificate = true;
        Assert.True(Validate(_first, host: "ADDED.local"));
        Assert.False(Validate(_replacement, SslPolicyErrors.None, "added.local"));
        Assert.Equal(0, CertificateChangedDialog.Prompts + UnknownCertificateDialog.Prompts);

        string saved = File.ReadAllText(SettingsFile);
        Assert.Contains(Line(_replacement), saved);
        Assert.Contains(Line(_first, "added.local"), saved);
    }

    [Fact]
    public void EveryChangeToThePinArrayIsSeenByTheNextCallback()
    {
        Classic.Default.KnownServers = [Line(_first)];
        Assert.True(Validate(_first));
        Classic.Default.KnownServers = [Line(_replacement)];
        Assert.True(Validate(_replacement));
        Assert.False(Validate(_first, SslPolicyErrors.None));

        // Edited in place, then the same array assigned again (the setter ignores that).
        Classic.Default.KnownServers[0] = Line(_first);
        Assert.True(Validate(_first));
        Assert.False(Validate(_replacement, SslPolicyErrors.None));
        var raw = Classic.Default.KnownServers;
        raw[0] = Line(_replacement);
        Classic.Default.KnownServers = raw;
        Assert.True(Validate(_replacement));
        Assert.False(Validate(_first, SslPolicyErrors.None));

        Pins.KnownServers = new() { [Host] = _first.GetCertHashString() };
        Assert.True(Validate(_first));
        Assert.False(Validate(_replacement, SslPolicyErrors.None));
        Pins.ReplaceCertificate(Host, _replacement.GetCertHashString());
        Assert.True(Validate(_replacement));
        Assert.False(Validate(_first, SslPolicyErrors.None));

        // Editing the returned dictionary changes nothing.
        var copy = Pins.KnownServers;
        copy[Host] = _first.GetCertHashString();
        copy.Clear();
        Assert.Equal(_replacement.GetCertHashString(), Assert.Single(Pins.KnownServers).Value);
        Assert.True(Validate(_replacement));
        Assert.False(Validate(_first, SslPolicyErrors.None));

        Pins.KnownServers = null!;
        Assert.Empty(Pins.KnownServers);
        Assert.True(Validate(_first, SslPolicyErrors.None));
        Classic.Default.KnownServers = null!;
        Assert.Empty(Pins.KnownServers);
        Assert.True(Validate(_replacement, SslPolicyErrors.None));
    }

    [Fact]
    public void ReplacingOrReloadingTheSettingsDiscardsParsedPins()
    {
        Classic.Default.KnownServers = [Line(_first)];
        Assert.True(Validate(_first));
        Classic.Default = NewSettings(Line(_replacement));
        Assert.True(Validate(_replacement));
        Assert.False(Validate(_first, SslPolicyErrors.None));

        using (var file = File.Create(SettingsFile))
            new XmlSerializer(typeof(Classic)).Serialize(file, NewSettings(Line(_first)));
        Assert.True(Validate(_replacement));
        Pins.Load();
        Assert.True(Validate(_first));
        Assert.False(Validate(_replacement, SslPolicyErrors.None));

        File.Delete(SettingsFile);
        Classic.Load();
        Assert.Empty(Pins.KnownServers);
    }

    [Fact]
    public async Task ConcurrentCallbacksSeeACompletePinListWhileItChanges()
    {
        // Two 1,024-line lists that both pin the target; the writer swaps and edits them under the readers.
        string[] a = [.. Enumerable.Range(0, 1023).Select(i => Line(_replacement, "host-" + i)), Line(_first)];
        string[] b = [Line(_first), .. Enumerable.Range(0, 1023).Select(i => Line(_first, "host-" + i))];
        Classic.Default.KnownServers = a;
        var cancel = TestContext.Current.CancellationToken;
        using var start = new ManualResetEventSlim();

        var writer = Task.Run(() =>
        {
            start.Wait(cancel);
            for (int i = 0; i < 200; i++)
            {
                var next = (string[])(i % 2 == 0 ? b : a).Clone();
                Classic.Default.KnownServers = next;
                next[i % 2 == 0 ? 1 : 0] = Line(_first, "edited-" + i);
            }
        }, cancel);
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            start.Wait(cancel);
            for (int i = 0; i < 300; i++)
            {
                Assert.True(Validate(_first));
                Assert.False(Validate(_replacement, SslPolicyErrors.None));
                var pins = Pins.KnownServers;
                Assert.Equal(1024, pins.Count);
                Assert.Equal(_first.GetCertHashString(), pins[Host]);
            }
        }, cancel)).ToArray();

        start.Set();
        await Task.WhenAll([.. readers, writer]);
        Assert.Equal(0, CertificateChangedDialog.Prompts + UnknownCertificateDialog.Prompts);
    }

    [Fact]
    public async Task ConcurrentFirstSightCallbacksKeepEveryNewPin()
    {
        Classic.Default.WarnUnrecognizedCertificate = false;
        var cancel = TestContext.Current.CancellationToken;
        await Task.WhenAll(Enumerable.Range(0, 32).Select(i =>
            Task.Run(() => Assert.True(Validate(_first, host: "host-" + i)), cancel)));

        Assert.Equal(32, Pins.KnownServers.Count);
        Classic.Default.WarnUnrecognizedCertificate = true;
        for (int i = 0; i < 32; i++)
        {
            Assert.True(Validate(_first, host: "HOST-" + i));
            Assert.False(Validate(_replacement, SslPolicyErrors.None, "host-" + i));
        }
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + Host, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    public void Dispose()
    {
        Classic.Default = _previous!;
        if (_previousPath != null)
            Classic.SettingsPath = _previousPath;
        XenAdmin.Program.MainWindow = null;
        Registry.SSLCertificateTypes = SSLCertificateTypes.None;
        CertificateChangedDialog.Prompts = UnknownCertificateDialog.Prompts = 0;
        CertificateChangedDialog.Result = UnknownCertificateDialog.Result = DialogResult.Cancel;
        _first.Dispose();
        _replacement.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
