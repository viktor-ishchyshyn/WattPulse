using System.IO;

namespace WattPulse.Services;

/// <summary>Bounded local error log. Diagnostic failures never interrupt sampling.</summary>
internal static class AppLog
{
    private static readonly object Sync = new();
    private static string? _file;
    private static string? _lastMessage;
    private static long _lastWrite;

    public static void Initialize(string directory)
    {
        lock (Sync) _file = Path.Combine(directory, "WattPulse.log");
    }

    public static void Warn(string message, Exception? exception = null)
    {
        lock (Sync)
        {
            if (_file is null) return;
            var now = Environment.TickCount64;
            if (message == _lastMessage && now - _lastWrite < 60_000) return;
            _lastMessage = message;
            _lastWrite = now;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                if (File.Exists(_file) && new FileInfo(_file).Length > 512 * 1024)
                    File.Move(_file, _file + ".1", overwrite: true);
                File.AppendAllText(_file, $"{DateTimeOffset.Now:O} {message} {exception}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine(e);
            }
        }
    }
}
