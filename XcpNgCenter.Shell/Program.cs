using System;
using Avalonia;
using System.IO;
using Avalonia.Logging;
using XcpNgCenter.Shell.Services;

namespace XcpNgCenter.Shell;

internal static class Program
{
    internal static StartupDiagnostics Startup { get; } = new(ShellPaths.GetLogRoot);

    internal static bool SafeMode { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--version"])
        {
            ShellConsole.WriteLine(ShellVersionInfo.Current.ToString(4));
            return;
        }

        if (ShellUpdateInstaller.TryRunBootstrapMode(args, out var bootstrapExitCode)
            || ShellUpdateInstaller.TryRunProtectedCleanupMode(args, out bootstrapExitCode))
        {
            Environment.ExitCode = bootstrapExitCode;
            return;
        }

        if (ShellUpdateInstaller.TryRunUpdateProgressMode(args, out var progressExitCode))
        {
            Environment.ExitCode = progressExitCode;
            return;
        }

        // An unelevated broker relaunches the app after a protected-directory update.
        if (ShellUpdateInstaller.TryRunRestartBrokerMode(args, out var restartExitCode))
        {
            Environment.ExitCode = restartExitCode;
            return;
        }

        // A staged new build runs headlessly while replacing the previous installation.
        if (ShellUpdateInstaller.TryRunApplyMode(args, out var updateExitCode))
        {
            Environment.ExitCode = updateExitCode;
            return;
        }

        // Helper modes above must remain headless, including on invalid input.
        SafeMode = args.Contains("--safe-mode", StringComparer.Ordinal);
        args = args.Where(arg => arg != "--safe-mode").ToArray();
        if (args is ["--desktop-smoke"])
        {
            ShellPaths.UseTemporaryProfile();
            args = [];
        }
        Environment.ExitCode = StartApplication(args, Startup, applicationArgs =>
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(applicationArgs),
            ShellUpdateInstaller.VerifyingRestart ? Console.Error.WriteLine : StartupDiagnostics.ReportWithoutDesktop);
    }

    internal static int StartApplication(string[] args, StartupDiagnostics startup,
        Func<string[], int> startDesktop, Action<string> reportFailure)
    {
        try
        {
            startup.Trace("process-start");
            args = ShellUpdateInstaller.PrepareApplicationStartup(args);
            startup.Trace("desktop-initializing");
            return RunDesktop(args, startDesktop, Console.Error);
        }
        catch (Exception error) when (!startup.Ready)
        {
            reportFailure(startup.RecordFailure(error));
            return 1;
        }
    }

    internal static int RunDesktop(string[] args, Func<string[], int> startDesktop, TextWriter errors,
        Func<string, Stream>? openCaptureOutput = null)
    {
        PerformanceCaptureSession? capture;
        try { capture = PerformanceCaptureSession.FromArguments(ref args, openCaptureOutput); }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            errors.WriteLine("Could not start performance capture: " + error.Message);
            return 1;
        }

        var exitCode = 0;
        try { exitCode = startDesktop(args); }
        finally
        {
            try { capture?.Dispose(); }
            catch (IOException error)
            {
                errors.WriteLine("Performance capture could not be completed: " + error.Message);
                exitCode = 1;
            }
        }
        return exitCode;
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        if (SafeMode)
        {
            if (OperatingSystem.IsWindows())
                builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
            else if (OperatingSystem.IsLinux())
                builder.With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] });
        }
        return builder.LogToTrace(level: LogEventLevel.Warning);
    }
}
