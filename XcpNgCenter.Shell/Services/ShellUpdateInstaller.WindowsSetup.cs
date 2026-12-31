using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace XcpNgCenter.Shell.Services;

public sealed partial class ShellUpdateInstaller
{
    // A managed install needs the ZIP for its out-of-process helpers and Setup for
    // the actual MSI upgrade. Never offer the portable file replacement as a fallback.
    private bool TrySelectInstaller(ShellUpdateOffer? offer, out ShellUpdateAsset? setup, out string reason)
    {
        setup = null;
        var instructions = ShellInstallation.GetUpdateInstructions(_installDirectory, out var installed);
        if (instructions != null)
        {
            if (!_isWindows || _architecture != Architecture.X64 || installed != ShellVersionInfo.Current
                || offer?.Asset == null || offer.WindowsSetup == null || offer.Version <= installed
                || offer.TagName != "v" + offer.Version.ToString(4)
                || ShellGitHubUpdateChecker.SelectPlatformAsset([offer.Asset], offer.Version, true, false, _architecture) == null
                || ShellGitHubUpdateChecker.SelectAsset([offer.WindowsSetup], ShellGitHubUpdateChecker.WindowsSetupName(offer.Version)) == null)
            {
                reason = instructions;
                return false;
            }
            setup = offer.WindowsSetup;
        }
        reason = string.Empty;
        return true;
    }

    // UAC starts the installed app. Do not elevate code from a custom folder
    // where the current unelevated user can replace it.
    private bool CanStartWindowsSetup() => _processElevatedProbe() || RequiresElevationForInstall;

    private static Version EnsureWindowsInstallation(string directory, Version? expected = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        RejectPathLinks(directory);
        ShellInstallation.GetUpdateInstructions(directory, out var installed);
        // Setup upgrades the machine-wide product at its registered location. A
        // copied folder, a stale marker or a concurrent upgrade must not target it.
        using var registration = Registry.LocalMachine.OpenSubKey(@"Software\Qutzl\XcpNgCenter.Shell");
        if (installed == null || expected != null && installed != expected
            || registration?.GetValue("InstallDirectory") is not string registered || !PathEquals(registered, directory)
            || registration.GetValue("ReleaseVersion") as string != installed.ToString(4))
            throw new InvalidOperationException("This copy does not match the registered Windows installation. Open Releases and run Windows Setup manually.");
        return installed;
    }

    private static bool ApplyWindowsSetup(string installDirectory, string updateRoot, Version version)
    {
        if (!IsCurrentProcessElevated() || !IsProtectedLaunchPath(updateRoot))
            throw new InvalidOperationException("Windows Setup requires protected administrator staging.");
        if (EnsureWindowsInstallation(installDirectory) >= version)
            throw new InvalidOperationException("A newer or identical version is already installed.");

        // The installed bootstrap authenticated this exact file in the protected
        // directory. Setup reads the registered path and retains the MSI for repair.
        var info = WindowsSetupStartInfo(updateRoot, version);
        RejectPathLinks(info.FileName);
        using var activity = SignalWindowsSetupRunning(updateRoot);
        using var setup = Process.Start(info) ?? throw new InvalidOperationException("Windows Setup could not start.");
        setup.WaitForExit();
        if (WindowsSetupRequiresReboot(setup.ExitCode)) return true;
        EnsureWindowsInstallation(installDirectory, version);
        return false;
    }

    private const string SetupRunningFile = "setup-running";

    // The unelevated broker may not be able to inspect the elevated process.
    // Windows removes this marker even if the helper exits unexpectedly.
    internal static FileStream SignalWindowsSetupRunning(string updateRoot) =>
        new(Path.Combine(updateRoot, SetupRunningFile), FileMode.CreateNew, FileAccess.Write,
            FileShare.Read | FileShare.Delete, 1, FileOptions.DeleteOnClose);

    internal static void CleanupAfterWindowsSetup(int brokerPid, Action<int> waitForExit, Action startCleanup)
    {
        // Setup has no portable rollback decision. Keep the result available until
        // the verified broker has finished reading it and reopening the desktop.
        try { waitForExit(brokerPid); }
        catch (Exception ex)
        {
            Trace.WriteLine($"Retaining Windows Setup staging because broker exit could not be confirmed: {ex}");
            return;
        }
        startCleanup();
    }

    internal static ProcessStartInfo WindowsSetupStartInfo(string updateRoot, Version version) => new()
    {
        FileName = Path.Combine(updateRoot, ShellGitHubUpdateChecker.WindowsSetupName(version)),
        WorkingDirectory = updateRoot,
        UseShellExecute = false,
        ArgumentList = { "/S" }
    };

    internal static bool WindowsSetupRequiresReboot(int exitCode) => exitCode switch
    {
        0 => false,
        3010 or 1641 => true,
        _ => throw new InvalidOperationException($"Windows Setup failed (exit {exitCode}). Check the Windows Installer event log.")
    };
}
