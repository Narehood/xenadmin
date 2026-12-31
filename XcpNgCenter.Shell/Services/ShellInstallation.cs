using System.Text.Json;

namespace XcpNgCenter.Shell.Services;

/// <summary>Identifies files owned by an installer so portable updates cannot bypass it.</summary>
internal static class ShellInstallation
{
    internal const string MarkerFileName = "XcpNgCenter.Shell.installation.json";
    private const string UnknownInstructions =
        "This installation is managed by a package installer. Open Releases to download an installer update.";

    internal static string? GetUpdateInstructions(string installDirectory) =>
        GetUpdateInstructions(installDirectory, out _);

    internal static string? GetUpdateInstructions(string installDirectory, out Version? windowsInstallerVersion)
    {
        windowsInstallerVersion = null;
        try
        {
            using var stream = File.OpenRead(Path.Combine(installDirectory, MarkerFileName));
            if (stream.Length > 4096)
                return UnknownInstructions;
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema)
                || !schema.TryGetInt32(out var version) || version != 1
                || !root.TryGetProperty("packageType", out var package)
                || package.ValueKind != JsonValueKind.String)
                return UnknownInstructions;
            if (package.GetString() == "msi")
            {
                if (root.TryGetProperty("version", out var release) && release.ValueKind == JsonValueKind.String
                    && Version.TryParse(release.GetString(), out var installed) && installed.Revision >= 0)
                    windowsInstallerVersion = installed;
                return "This copy is managed by Windows Installer. Open Releases and run Windows Setup to upgrade it. Your saved connections and settings are kept.";
            }
            return package.GetString() switch
            {
                "deb" => "This copy is managed by Debian packages. Open Releases to download the DEB update, then install it with your package manager. Your saved connections and settings are kept.",
                "rpm" => "This copy is managed by RPM packages. Open Releases to download the RPM update, then install it with your package manager. Your saved connections and settings are kept.",
                _ => UnknownInstructions
            };
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // An unreadable or malformed marker must not enable replacing package-owned files.
            return UnknownInstructions;
        }
    }

    internal static void EnsurePortable(string installDirectory)
    {
        if (GetUpdateInstructions(installDirectory) is { } instructions)
            throw new InvalidOperationException(instructions);
    }
}
