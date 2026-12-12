using System.Diagnostics;
using System.Text.Json;

namespace XcpNgCenter.Shell.Services;

/// <summary>
/// Persists hostname → certificate hash pins for shell TOFU (separate from WinForms KnownServers).
/// </summary>
public sealed class TofuCertificateStore
{
    private static readonly log4net.ILog Log =
        log4net.LogManager.GetLogger(typeof(TofuCertificateStore));

    private readonly object _gate = new();
    private readonly string _path;
    private Dictionary<string, string> _pins = new(StringComparer.OrdinalIgnoreCase);

    public TofuCertificateStore(string? path = null)
    {
        _path = path ?? Path.Combine(ShellPaths.GetConfigRoot(ensureExists: false), "known-servers.json");
        Load();
    }

    public string? LoadError { get; private set; }

    /// <summary>Last persistence error, if any (cleared on successful save).</summary>
    public string? LastSaveError { get; private set; }

    public bool TryGet(string hostname, out string hash)
    {
        lock (_gate)
            return _pins.TryGetValue(hostname, out hash!);
    }

    public void Set(string hostname, string hash)
    {
        lock (_gate)
        {
            if (LoadError != null)
                throw new InvalidOperationException(LoadError);
            _pins[hostname] = hash;
            Save();
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
                return _pins.Count;
        }
    }

    public bool Remove(string hostname)
    {
        if (string.IsNullOrWhiteSpace(hostname))
            return false;

        lock (_gate)
        {
            if (!_pins.Remove(hostname.Trim()))
                return false;
            Save();
            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (_pins.Count == 0)
                return;
            _pins.Clear();
            Save();
        }
    }

    private void Load()
    {
        try
        {
            var json = File.ReadAllText(_path);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (loaded == null || loaded.Any(pin => string.IsNullOrWhiteSpace(pin.Key) || string.IsNullOrWhiteSpace(pin.Value)))
                throw new InvalidDataException("Invalid certificate pin data.");
            _pins = new Dictionary<string, string>(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A new profile has no pins yet.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                    or InvalidDataException or ArgumentException)
        {
            Log.Warn($"Failed to load TOFU pins from '{_path}'", ex);
            LoadError = "Cannot read saved certificate pins. Check known-servers.json and restart before connecting.";
        }
    }

    private void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(_pins, new JsonSerializerOptions { WriteIndented = true });
            AtomicJsonFile.Write(_path, json);
            LastSaveError = null;
        }
        catch (Exception ex)
        {
            LastSaveError = ex.Message;
            Log.Warn($"Failed to persist TOFU pins to '{_path}': {ex.Message}", ex);
            Debug.WriteLine($"TOFU pin save failed: {ex}");
        }
    }
}
