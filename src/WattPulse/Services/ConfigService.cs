using System.IO;
using System.Text.Json;
using WattPulse.Models;

namespace WattPulse.Services;

public sealed class ConfigService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly object _sync = new();
    private FileSystemWatcher? _watcher;
    public string? RecoveredConfigPath { get; private set; }
    private AppConfig _current = new();

    public string ConfigFilePath { get; }

    public event EventHandler<AppConfig>? ConfigChanged;

    public ConfigService(string? explicitConfigPath = null)
    {
        ConfigFilePath = explicitConfigPath ?? ResolveDefaultConfigPath();
    }

    public AppConfig Current
    {
        get
        {
            lock (_sync)
            {
                return _current with { };
            }
        }
    }

    public AppConfig LoadOrCreate()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(ConfigFilePath))
                {
                    var json = File.ReadAllText(ConfigFilePath);
                    _current = Parse(json);
                    return _current with { };
                }
            }
            catch (JsonException ex)
            {
                PreserveInvalidFile(ex);
            }

            _current = new AppConfig().Normalize();
            SaveInternal(_current);
            return _current with { };
        }
    }

    public void Save(AppConfig config)
    {
        AppConfig normalized;
        lock (_sync)
        {
            normalized = config.Normalize();
            // A manual edit can leave a malformed file while the app is running.
            // Preserve that edit before a tray action or window move writes new settings.
            if (File.Exists(ConfigFilePath))
            {
                try { Parse(File.ReadAllText(ConfigFilePath)); }
                catch (JsonException ex) { PreserveInvalidFile(ex); }
            }
            SaveInternal(normalized);
            _current = normalized;
        }

        ConfigChanged?.Invoke(this, normalized with { });
    }

    /// <summary>
    /// Atomically reads the latest valid on-disk config.json, applies a targeted transform,
    /// and writes back so concurrent manual edits are preserved across UI actions.
    /// </summary>
    public AppConfig Update(Func<AppConfig, AppConfig> transform)
    {
        AppConfig normalized;
        lock (_sync)
        {
            var baseline = _current with { };
            if (File.Exists(ConfigFilePath))
            {
                try
                {
                    baseline = Parse(File.ReadAllText(ConfigFilePath));
                }
                catch (JsonException ex)
                {
                    PreserveInvalidFile(ex);
                }
            }

            normalized = transform(baseline with { }).Normalize();
            SaveInternal(normalized);
            _current = normalized;
        }

        ConfigChanged?.Invoke(this, normalized with { });
        return normalized with { };
    }

    public void StartWatching()
    {
        var directory = Path.GetDirectoryName(ConfigFilePath);
        var fileName = Path.GetFileName(ConfigFilePath);
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        Directory.CreateDirectory(directory);

        _watcher?.Dispose();
        _watcher = new FileSystemWatcher(directory, fileName)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            EnableRaisingEvents = true
        };

        _watcher.Changed += OnFileModified;
        _watcher.Created += OnFileModified;
        _watcher.Renamed += OnFileModified;
    }

    private static AppConfig Parse(string json) =>
        (JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? throw new JsonException()).Normalize();

    private void PreserveInvalidFile(JsonException error)
    {
        var backup = $"{ConfigFilePath}.{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.invalid";
        File.Copy(ConfigFilePath, backup);
        RecoveredConfigPath = backup;
        AppLog.Warn("Invalid config, original preserved.", error);
    }

    private void OnFileModified(object sender, FileSystemEventArgs e)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                Thread.Sleep(100);
                AppConfig normalized;
                lock (_sync)
                {
                    if (_watcher is null || !File.Exists(ConfigFilePath)) return;
                    normalized = Parse(File.ReadAllText(ConfigFilePath));
                    if (normalized == _current) return; // suppress only our own actual content
                    _current = normalized;
                }
                ConfigChanged?.Invoke(this, normalized with { });
                return;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                if (attempt == 3) AppLog.Warn("Config reload failed. Keeping previous settings.", ex);
            }
        }
    }

    private void SaveInternal(AppConfig config)
    {
        var directory = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        var temp = $"{ConfigFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(config, JsonOptions));
            File.Move(temp, ConfigFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    internal static bool IsInstalledProgramFilesDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        var full = Path.GetFullPath(directoryPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        return IsSubPathOf(full, pf) || IsSubPathOf(full, pf86);
    }

    private static bool IsSubPathOf(string candidate, string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        var normalizedRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return candidate.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveDefaultConfigPath()
    {
        // Installed builds under Program Files store user config in %LocalAppData%\WattPulse
        // so upgrades/uninstalls keep user preferences cleanly separated from binaries.
        if (IsInstalledProgramFilesDirectory(AppContext.BaseDirectory) ||
            File.Exists(Path.Combine(AppContext.BaseDirectory, "WattPulse.installed")))
        {
            var appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WattPulse");
            Directory.CreateDirectory(appDataDir);
            return Path.Combine(appDataDir, "config.json");
        }

        // Portable builds keep config.json right next to WattPulse.exe.
        var portablePath = Path.Combine(AppContext.BaseDirectory, "config.json");
        try
        {
            var probePath = Path.Combine(AppContext.BaseDirectory, $".wattpulse_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probePath, string.Empty);
            File.Delete(probePath);
            return portablePath;
        }
        catch
        {
            var appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WattPulse");
            Directory.CreateDirectory(appDataDir);
            return Path.Combine(appDataDir, "config.json");
        }
    }

    public void Dispose()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
    }
}
