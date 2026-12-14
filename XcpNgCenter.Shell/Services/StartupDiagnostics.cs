using System.Runtime.InteropServices;
using System.Text;

namespace XcpNgCenter.Shell.Services;

// Keep this independent of the desktop libraries. Loading them can itself fail.
internal sealed class StartupDiagnostics(Func<string> logRoot)
{
    private string _stage = "process-start";
    internal bool Ready { get; private set; }

    private static string Prefix =>
        $"{DateTimeOffset.UtcNow:O} pid={Environment.ProcessId} app={ThisAssembly.InformationalData.Version} runtime={Environment.Version}";

    internal void Trace(string stage)
    {
        _stage = stage;
        try
        {
            var path = GetPath("startup-trace.log");
            if (new FileInfo(path) is { Exists: true, Length: > 128 * 1024 })
                File.Move(path, path + ".previous", overwrite: true);
            File.AppendAllText(path, $"{Prefix} {stage}{Environment.NewLine}");
        }
        catch (Exception e) when (IsLogFailure(e)) { }
    }

    internal void MarkReady()
    {
        Trace("post-window-startup");
        Ready = true;
    }

    internal string RecordFailure(Exception error)
    {
        string stage = _stage;
        string? path = null;
        try
        {
            var details = new StringBuilder().AppendLine($"{Prefix} failed after {stage}");
            // Exception messages and command lines can contain profile data.
            for (Exception? cause = error; cause != null; cause = cause.InnerException)
                details.AppendLine($"{cause.GetType().FullName} (0x{cause.HResult:X8})")
                    .AppendLine(cause.StackTrace);

            var destination = GetPath("startup-crash.log");
            File.WriteAllText(destination, details.ToString());
            path = destination;
        }
        catch (Exception e) when (IsLogFailure(e)) { }

        Trace("fatal");
        var reason = error.GetBaseException();
        return $"{ShellBranding.DisplayName} could not start after {stage}.\n\n" +
            $"{reason.GetType().Name} (0x{reason.HResult:X8})\n\n" +
            (path == null ? "The startup log could not be written." : $"Startup log:\n{path}") +
            "\n\nIf this followed an update, extract the complete Windows ZIP or Linux archive into a new folder. Keep your existing profile.";
    }

    private string GetPath(string name)
    {
        var root = logRoot();
        if (!Path.IsPathFullyQualified(root))
            throw new IOException("The local application data folder is unavailable.");
        Directory.CreateDirectory(root);
        return Path.Combine(root, name);
    }

    private static bool IsLogFailure(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException;

    internal static void ReportWithoutDesktop(string message)
    {
        Console.Error.WriteLine(message);
        if (OperatingSystem.IsWindows() && Environment.UserInteractive && !ShellPaths.IsDesktopSmoke)
            MessageBoxW(IntPtr.Zero, message, ShellBranding.DisplayName + " - Startup failed", 0x10);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr owner, string message, string caption, uint type);
}
