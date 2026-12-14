using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace XcpNgCenter.Shell.Services;

internal static class DesktopDiagnostics
{
    internal sealed record Launch(DateTimeOffset StartedUtc, Version Version, Version Runtime, string Stage)
    {
        public override string ToString() =>
            $"{StartedUtc.LocalDateTime:g}   ·   {Version}   ·   {Stage.Replace('-', ' ')}";
    }

    internal sealed record Integrity(int Checked, int Missing, int Changed)
    {
        public override string ToString() =>
            $"{Checked} package files checked   ·   {Missing} missing   ·   {Changed} changed";
    }

    internal static string EnvironmentSummary =>
        $"{ShellBranding.DisplayName} {ShellVersionInfo.Display}   ·   .NET {Environment.Version}   ·   " +
        $"Avalonia {typeof(Avalonia.Application).Assembly.GetName().Version}\n" +
        $"{RuntimeInformation.OSDescription}   ·   {RuntimeInformation.ProcessArchitecture}   ·   " +
        (Program.SafeMode ? "Safe mode" : "Normal startup");

    // Never export the raw trace, process IDs, crash stacks, environment variables or configuration.
    internal static Launch[] ReadHistory(string root)
    {
        var launches = new List<Launch>();
        var active = new Dictionary<int, int>();
        foreach (var name in new[] { "startup-trace.log.previous", "startup-trace.log" })
        {
            var path = Path.Combine(root, name);
            if (new FileInfo(path) is not { Exists: true, Length: <= 512 * 1024 }) continue;
            foreach (var line in File.ReadLines(path))
            {
                var fields = line.Split(' ');
                if (fields.Length != 5
                    || !DateTimeOffset.TryParseExact(fields[0], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                    || !fields[1].StartsWith("pid=") || !int.TryParse(fields[1].AsSpan(4), out var pid)
                    || !fields[2].StartsWith("app=") || !Version.TryParse(fields[2].AsSpan(4), out var app)
                    || !fields[3].StartsWith("runtime=") || !Version.TryParse(fields[3].AsSpan(8), out var runtime))
                    continue;
                var stage = fields[4];
                if (stage == "process-start")
                {
                    active[pid] = launches.Count;
                    launches.Add(new Launch(time, app, runtime, stage));
                }
                else if (active.TryGetValue(pid, out var index) && stage is "desktop-initializing"
                    or "application-resources" or "splash-shown" or "bootstrap-begin" or "bootstrap-done"
                    or "safe-mode" or "viewmodel-created" or "mainwindow-created" or "mainwindow-shown"
                    or "post-window-startup" or "fatal")
                {
                    var last = launches[index];
                    launches[index] = last with { Stage = stage switch
                    {
                        "fatal" => $"Failed after {last.Stage}",
                        "post-window-startup" => "Ready",
                        _ => stage
                    }};
                    if (stage is "fatal" or "post-window-startup") active.Remove(pid);
                }
            }
        }
        return launches.TakeLast(12).Reverse().ToArray();
    }

    internal static string Report(Launch[] history, Integrity? files) =>
        JsonSerializer.Serialize(new { EnvironmentSummary, Launches = history, WindowsPackage = files },
            new JsonSerializerOptions { WriteIndented = true });

    internal static Integrity CompareLocalZip(string path, string directory, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        return CompareZip(file, directory, token);
    }

    // Only open files discovered on disk. An archive name is a lookup key, never a path.
    internal static Integrity CompareZip(Stream source, string directory, CancellationToken token)
    {
        const long sizeLimit = 4L * 1024 * 1024 * 1024;
        token.ThrowIfCancellationRequested();
        if (!source.CanSeek || source.Length > sizeLimit) throw new InvalidDataException();
        using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        var files = new DirectoryInfo(directory).EnumerateFiles()
            .ToDictionary(file => file.Name, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int missing = 0, changed = 0;
        long remaining = sizeLimit;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName;
            if (name.IndexOfAny(['/', '\\', ':']) >= 0
                || !(name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))) continue;
            if (!seen.Add(name) || seen.Count > 5000 || (remaining -= entry.Length) < 0)
                throw new InvalidDataException();
            if (!files.TryGetValue(name, out var installed)) { missing++; continue; }
            if (installed.Attributes.HasFlag(FileAttributes.ReparsePoint) || installed.Length != entry.Length)
            {
                changed++;
                continue;
            }
            using var file = installed.OpenRead();
            using var original = entry.Open();
            if (!SHA256.HashData(file).AsSpan().SequenceEqual(SHA256.HashData(original))) changed++;
        }
        if (!seen.Contains("XcpNgCenter.Shell.exe") || !seen.Contains("XcpNgCenter.Shell.dll")
            || !seen.Contains("coreclr.dll")) throw new InvalidDataException();
        return new Integrity(seen.Count, missing, changed);
    }
}
