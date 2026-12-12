using System.Diagnostics;
using System.IO.Pipes;

namespace XcpNgCenter.Shell.Services;

public sealed partial class ShellUpdateInstaller
{
    private const string CommitMarker = "desktop-accepted";
    private const string RestoreResult = "restore-result.json";
    private const string PipeVariable = "XCPNG_DESKTOP_READY";
    private static readonly List<string> PendingCleanup = [];
    private static readonly string? RestartId = Environment.GetEnvironmentVariable(PipeVariable);
    internal static bool VerifyingRestart => Guid.TryParseExact(RestartId, "N", out _);

    internal enum RestartDecision { Unknown, Accepted, Restore }

    internal static RestartDecision WaitForRestartDecision(string prefix, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (File.Exists(prefix + ".accepted")) return RestartDecision.Accepted;
            if (File.Exists(prefix + ".restore")) return RestartDecision.Restore;
            Thread.Sleep(100);
        }
        return RestartDecision.Unknown;
    }

    internal static async Task<bool> ConfirmDesktopReadyAsync()
    {
        var directories = PendingCleanup.ToArray();
        PendingCleanup.Clear();
        if (VerifyingRestart)
        {
            Environment.SetEnvironmentVariable(PipeVariable, null);
            // Losing the broker does not invalidate the visible desktop. It also
            // cannot authorize cleanup of the only copy of the previous build.
            if (!await SignalReadyAsync(RestartId!)) return false;
        }
        _ = CleanupAfterCommitAsync(directories);
        return true;
    }

    private static async Task CleanupAfterCommitAsync(string[] directories)
    {
        // Only the verified installer can confirm that the broker's decision
        // arrived. A client that merely sent a signal must not delete its backup.
        var launch = directories.FirstOrDefault(path => HasRandomDirectoryName(path, LaunchPrefix));
        if (VerifyingRestart && launch != null)
        {
            var marker = Path.Combine(launch, CommitMarker);
            for (var attempt = 0; attempt < 120; attempt++)
            {
                if (File.Exists(marker)) break;
                await Task.Delay(1000).ConfigureAwait(false);
            }
            if (!File.Exists(marker)) return;
        }
        foreach (var directory in directories)
            ScheduleCleanup(directory);
    }

    internal static async Task<bool> SignalReadyAsync(string id, int timeoutMilliseconds = 5000)
    {
        using var deadline = new CancellationTokenSource(timeoutMilliseconds);
        try
        {
            using var pipe = new NamedPipeClientStream(".", "xcpng-" + id, PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            await pipe.WriteAsync(new byte[] { 1 }, deadline.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException
                                   or OperationCanceledException or InvalidOperationException)
        {
            Trace.WriteLine($"Could not signal desktop readiness ({ex.GetType().Name}).");
            return false;
        }
    }

    private sealed class RestartStateUnknownException(Exception error)
        : IOException("Could not confirm that the updated process stopped. The backup was retained.", error);

    internal static async Task<bool> StartAndVerifyAsync(ProcessStartInfo info, TimeSpan timeout)
    {
        var id = Guid.NewGuid().ToString("N");
        info.Environment[PipeVariable] = id;
        using var pipe = new NamedPipeServerStream("xcpng-" + id, PipeDirection.In, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var deadline = new CancellationTokenSource(timeout);
        using var child = Process.Start(info);
        if (child == null) return false;
        try
        {
            child.EnableRaisingEvents = true;
            child.Exited += CancelWait;
            if (child.HasExited) return false;
            await pipe.WaitForConnectionAsync(deadline.Token).ConfigureAwait(false);
            var response = new byte[1];
            if (await pipe.ReadAsync(response, deadline.Token).ConfigureAwait(false) == 1
                && response[0] == 1 && !child.HasExited)
                return true;
        }
        catch (Exception ex) { Trace.WriteLine($"Desktop readiness failed: {ex.Message}"); }
        finally { child.Exited -= CancelWait; }

        void CancelWait(object? sender, EventArgs args)
        {
            try { deadline.Cancel(); }
            catch (ObjectDisposedException) { /* Exit raced successful delivery. */ }
        }

        // Limit termination to our failed restart and its descendants. A partial
        // tree kill can leave files in use even if the root has already exited.
        try
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            if (!child.WaitForExit(10_000)) throw new TimeoutException();
        }
        catch (InvalidOperationException) when (child.HasExited) { /* Exited just before Kill. */ }
        catch (Exception ex)
        {
            throw new RestartStateUnknownException(ex);
        }
        return false;
    }
}
