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
    private DateTime _lastSelfWriteUtc = DateTime.MinValue;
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
                return _current;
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
                    var loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                    _current = (loaded ?? new AppConfig()).Normalize();
                    return _current;
                }
            }
            catch
            {
                // Corrupt or unreadable JSON falls back to defaults and re-saves a valid config.
            }

            _current = new AppConfig().Normalize();
            SaveInternal(_current);
            return _current;
        }
    }

    public void Save(AppConfig config)
    {
        AppConfig normalized;
        lock (_sync)
        {
            normalized = config.Normalize();
            _current = normalized;
            SaveInternal(normalized);
        }

        ConfigChanged?.Invoke(this, normalized);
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

    private void OnFileModified(object sender, FileSystemEventArgs e)
    {
        if ((DateTime.UtcNow - _lastSelfWriteUtc).TotalMilliseconds < 600)
        {
            return;
        }

        // Brief retry loop because editors (Notepad, VS Code) may still hold the file handle momentarily.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                Thread.Sleep(120);
                if (!File.Exists(ConfigFilePath))
                {
                    return;
                }

                var json = File.ReadAllText(ConfigFilePath);
                var reloaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (reloaded is null)
                {
                    return;
                }

                var normalized = reloaded.Normalize();
                lock (_sync)
                {
                    _current = normalized;
                }

                ConfigChanged?.Invoke(this, normalized);
                return;
            }
            catch
            {
                // Retry on transient sharing violation or partial write.
            }
        }
    }

    private void SaveInternal(AppConfig config)
    {
        var directory = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(config, JsonOptions);
        var tempPath = ConfigFilePath + ".tmp";

        _lastSelfWriteUtc = DateTime.UtcNow;
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, ConfigFilePath, overwrite: true);
        _lastSelfWriteUtc = DateTime.UtcNow;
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
        if (IsInstalledProgramFilesDirectory(AppContext.BaseDirectory))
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
            var probePath = Path.Combine(AppContext.BaseDirectory, ".wattpulse_write_probe");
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
