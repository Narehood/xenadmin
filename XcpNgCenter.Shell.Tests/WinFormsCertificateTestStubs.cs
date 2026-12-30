#nullable disable
// Minimal dependencies for compile-linked XenAdmin/Settings.cs, XenAdmin/Properties/Settings.cs and
// XenAdmin/Network/SSL.cs. Pin storage, parsing, XML reload and the callback stay production source;
// only Windows UI, registry and session-restore edges are substituted.
namespace System.Windows.Forms
{
    public enum DialogResult { OK, Cancel }
    public static class Application { public static void Exit() => throw new PlatformNotSupportedException(); }
    // The XML serializer needs this public collection. VMware history stays empty.
    public sealed class AutoCompleteStringCollection : System.Collections.ObjectModel.Collection<string> { }
}

namespace XenAdmin
{
    internal sealed class TestMainWindow { public void CloseSplashScreen() => throw new PlatformNotSupportedException(); }

    internal static class Program
    {
        public static byte[] MainPassword;
        public static bool RunInAutomatedTestMode => throw new PlatformNotSupportedException();
        public static bool SkipSessionSave { get; set; }
        public static TestMainWindow MainWindow { get; set; }
        public static void Invoke(TestMainWindow window, Action callback) => callback();
        public static void AssertOnEventThread() => throw new PlatformNotSupportedException();
        public static Version Version => typeof(XenAdmin.Network.XenConnection).Assembly.GetName().Version;
    }
}

namespace XenAdmin.Core
{
    internal enum SSLCertificateTypes { None, Changed, All }

    internal static class Registry
    {
        public static bool AllowCredentialSave => throw new PlatformNotSupportedException();
        public static SSLCertificateTypes SSLCertificateTypes { get; set; }
    }
}

namespace XenAdmin.Dialogs
{
    // Reached only if saving Settings.xml fails; a test must not pass through it.
    internal abstract class UnavailableDialog : IDisposable
    {
        protected UnavailableDialog() => throw new PlatformNotSupportedException();
        public string WindowTitle { get; set; }
        public System.Windows.Forms.DialogResult ShowDialog(object owner = null) => throw new PlatformNotSupportedException();
        public void Dispose() { }
    }

    internal sealed class ErrorDialog : UnavailableDialog { public ErrorDialog(string message) { } }
    internal sealed class WarningDialog : UnavailableDialog { public WarningDialog(string message) { } }
}

namespace XenAdmin.Dialogs.RestoreSession
{
    internal sealed class SaveAndRestoreDialog : XenAdmin.Dialogs.UnavailableDialog { }

    internal sealed class LoadSessionDialog : XenAdmin.Dialogs.UnavailableDialog
    {
        public LoadSessionDialog(bool retry) { }
        public string Password => throw new PlatformNotSupportedException();
    }
}

namespace XenAdmin.Dialogs.Network
{
    using System.Security.Cryptography.X509Certificates;
    using System.Windows.Forms;

    // Records each prompt. OK persists the pin exactly as the real dialog's OK handler does.
    internal sealed class UnknownCertificateDialog : IDisposable
    {
        public static int Prompts;
        public static DialogResult Result = DialogResult.Cancel;
        private readonly X509Certificate _certificate;
        private readonly string _hostname;

        public UnknownCertificateDialog(X509Certificate certificate, string hostname)
        {
            _certificate = certificate;
            _hostname = hostname;
        }

        public DialogResult ShowDialog(object owner)
        {
            Prompts++;
            if (Result == DialogResult.OK)
                Settings.AddCertificate(_certificate.GetCertHashString(), _hostname);
            return Result;
        }

        public void Dispose() { }
    }

    internal sealed class CertificateChangedDialog : IDisposable
    {
        public static int Prompts;
        public static DialogResult Result = DialogResult.Cancel;
        private readonly X509Certificate _certificate;
        private readonly string _hostname;

        public CertificateChangedDialog(X509Certificate certificate, string hostname)
        {
            _certificate = certificate;
            _hostname = hostname;
        }

        public DialogResult ShowDialog(object owner)
        {
            Prompts++;
            if (Result == DialogResult.OK)
                Settings.ReplaceCertificate(_hostname, _certificate.GetCertHashString());
            return Result;
        }

        public void Dispose() { }
    }
}
