using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace WattPulse.Services;

internal interface IStartupTasks
{
    string? Read(string name);
    void Register(string name, string xml, string user);
    void Delete(string name);
}

internal sealed class WindowsStartupTasks : IStartupTasks
{
    private readonly dynamic _root;

    public WindowsStartupTasks()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        _root = service.GetFolder(@"\");
    }

    public string? Read(string name)
    {
        try { return (string)_root.GetTask(name).Xml; }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070002)) { return null; }
        catch (FileNotFoundException) { return null; }
    }

    public void Register(string name, string xml, string user)
    {
        const int createOrUpdate = 6, interactiveToken = 3;
        _root.RegisterTask(name, xml, createOrUpdate, user, null, interactiveToken);
    }

    public void Delete(string name) => _root.DeleteTask(name, 0);
}

/// <summary>One task per user and app location. Only a matching v1.1 task is migrated.</summary>
public sealed class StartupService
{
    private const string LegacyTask = "WattPulse";
    private readonly object _sync = new();
    private readonly string _exe;
    private readonly string _user;
    private readonly string _sid;
    private readonly Func<IStartupTasks> _connect;
    private volatile int _cached = -1;

    internal string TaskName { get; }
    public bool? CachedEnabled => _cached switch { 0 => false, 1 => true, _ => null };

    public StartupService() : this(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "WattPulse.exe"),
        () => new WindowsStartupTasks()) { }

    internal StartupService(string exe, Func<IStartupTasks> connect)
    {
        _exe = Path.GetFullPath(exe);
        _connect = connect;
        using var identity = WindowsIdentity.GetCurrent();
        _user = identity.Name;
        _sid = identity.User!.Value;
        var directory = Path.GetDirectoryName(_exe)!;
        var location = Encoding.UTF8.GetBytes(directory.ToUpperInvariant());
        var key = Convert.ToHexString(SHA256.HashData(location))[..16];
        TaskName = $"WattPulse-{_sid}-{key}";
    }

    private bool Owns(string? xml, bool allowVersionChange = false)
    {
        if (xml is null) return false;
        var task = XDocument.Parse(xml);
        var user = task.Descendants().FirstOrDefault(e => e.Name.LocalName == "Principal")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "UserId")?.Value;
        if (!string.Equals(_user, user, StringComparison.OrdinalIgnoreCase) && _sid != user) return false;
        var command = task.Descendants().SingleOrDefault(e => e.Name.LocalName == "Command")?.Value.Trim('"');
        if (string.Equals(command, _exe, StringComparison.OrdinalIgnoreCase)) return true;
        // A new portable release in the same directory may replace an older
        // versioned portable task when the user explicitly enables startup.
        static bool Portable(string path) =>
            Path.GetFileName(path).StartsWith("WattPulse-v", StringComparison.OrdinalIgnoreCase) &&
            path.EndsWith("-win-x64-portable.exe", StringComparison.OrdinalIgnoreCase);
        return allowVersionChange && command != null && Portable(command) && Portable(_exe) &&
            string.Equals(Path.GetDirectoryName(command), Path.GetDirectoryName(_exe), StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractCommand(string? xml)
    {
        if (xml is null) return null;
        return XDocument.Parse(xml).Descendants().SingleOrDefault(e => e.Name.LocalName == "Command")?.Value.Trim('"');
    }

    private bool IsActive(string? xml, bool allowVersionChange = false) =>
        xml != null && Owns(xml, allowVersionChange) &&
        !XDocument.Parse(xml).Descendants().Any(e => e.Name.LocalName == "Enabled" && e.Value == "false");

    public bool? Refresh()
    {
        lock (_sync)
        {
            try
            {
                var scheduler = _connect();
                var current = scheduler.Read(TaskName);
                var legacy = scheduler.Read(LegacyTask);
                var currentActive = IsActive(current, allowVersionChange: true);
                var legacyActive = IsActive(legacy, allowVersionChange: true);

                // If an older portable binary in this folder was replaced (deleted), re-point the
                // active folder or legacy v1.1 task to the current portable executable automatically.
                if (currentActive && !Owns(current, allowVersionChange: false) &&
                    ExtractCommand(current) is { } oldExe && !File.Exists(oldExe))
                {
                    currentActive = TryMigratePortableTask(scheduler, deleteLegacy: false);
                }

                if (legacyActive && !Owns(legacy, allowVersionChange: false) &&
                    ExtractCommand(legacy) is { } oldLegacyExe && !File.Exists(oldLegacyExe))
                {
                    if (currentActive)
                    {
                        try { scheduler.Delete(LegacyTask); }
                        catch (Exception ex) { AppLog.Warn("Unable to clean up legacy portable startup task.", ex); }
                        legacyActive = false;
                    }
                    else if (current is null)
                    {
                        var migrated = TryMigratePortableTask(scheduler, deleteLegacy: true);
                        currentActive = migrated;
                        legacyActive = false;
                    }
                    else
                    {
                        // Destination task already exists (intentionally disabled or owned by another app):
                        // do not overwrite it, and do not report the deleted legacy binary as active.
                        legacyActive = false;
                    }
                }

                _cached = currentActive || legacyActive ? 1 : 0;
            }
            catch (Exception ex)
            {
                _cached = -1;
                AppLog.Warn("Unable to query startup task.", ex);
            }
            return CachedEnabled;
        }
    }

    private bool TryMigratePortableTask(IStartupTasks scheduler, bool deleteLegacy)
    {
        if (!File.Exists(_exe))
        {
            return false;
        }

        try
        {
            scheduler.Register(TaskName, BuildTaskXml(_exe, Path.GetDirectoryName(_exe)!, _user), _user);
            if (!IsActive(scheduler.Read(TaskName)))
            {
                return false;
            }

            if (deleteLegacy)
            {
                try { scheduler.Delete(LegacyTask); }
                catch (Exception ex) { AppLog.Warn("Unable to delete migrated legacy startup task.", ex); }
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Unable to migrate portable startup task.", ex);
            return false;
        }
    }

    public (bool Success, string? ErrorMessage) SetEnabled(bool enable)
    {
        lock (_sync)
        {
            try
            {
                var scheduler = _connect();
                var current = scheduler.Read(TaskName);
                var legacy = scheduler.Read(LegacyTask);
                if (enable)
                {
                    if (!File.Exists(_exe)) throw new FileNotFoundException(_exe);
                    if (current != null && !Owns(current, allowVersionChange: true))
                        throw new InvalidOperationException("Startup task belongs to another application.");
                    scheduler.Register(TaskName, BuildTaskXml(_exe, Path.GetDirectoryName(_exe)!, _user), _user);
                    if (!IsActive(scheduler.Read(TaskName)))
                        throw new InvalidOperationException("Cannot verify startup task.");
                }
                else if (Owns(current, allowVersionChange: true)) scheduler.Delete(TaskName);

                if (Owns(legacy, allowVersionChange: true)) scheduler.Delete(LegacyTask);
                _cached = enable ? 1 : 0;
                return (true, null);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Startup task update failed.", ex);
                Refresh();
                return (false, ex.Message);
            }
        }
    }

    /// <summary>
    /// Builds a Windows Task Scheduler 1.2 XML definition that runs WattPulse at logon
    /// with highest privileges, works even when booting on battery, and never expires.
    /// </summary>
    public static string BuildTaskXml(string executablePath, string workingDirectory, string userId)
    {
        var escapedExe = SecurityElement.Escape(executablePath) ?? executablePath;
        var escapedDir = SecurityElement.Escape(workingDirectory) ?? workingDirectory;
        var escapedUser = SecurityElement.Escape(userId) ?? userId;

        return $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo>
                    <Description>Запуск утиліти WattPulse для моніторингу енергоспоживання з правами адміністратора без UAC-запиту.</Description>
                    <Author>{escapedUser}</Author>
                  </RegistrationInfo>
                  <Triggers>
                    <LogonTrigger>
                      <Enabled>true</Enabled>
                      <UserId>{escapedUser}</UserId>
                      <Delay>PT5S</Delay>
                    </LogonTrigger>
                  </Triggers>
                  <Principals>
                    <Principal id="Author">
                      <UserId>{escapedUser}</UserId>
                      <LogonType>InteractiveToken</LogonType>
                      <RunLevel>HighestAvailable</RunLevel>
                    </Principal>
                  </Principals>
                  <Settings>
                    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <AllowHardTerminate>true</AllowHardTerminate>
                    <StartWhenAvailable>true</StartWhenAvailable>
                    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                    <IdleSettings>
                      <StopOnIdleEnd>false</StopOnIdleEnd>
                      <RestartOnIdle>false</RestartOnIdle>
                    </IdleSettings>
                    <AllowStartOnDemand>true</AllowStartOnDemand>
                    <Enabled>true</Enabled>
                    <Hidden>false</Hidden>
                    <RunOnlyIfIdle>false</RunOnlyIfIdle>
                    <WakeToRun>false</WakeToRun>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                    <Priority>7</Priority>
                  </Settings>
                  <Actions Context="Author">
                    <Exec>
                      <Command>{escapedExe}</Command>
                      <Arguments>--autostart</Arguments>
                      <WorkingDirectory>{escapedDir}</WorkingDirectory>
                    </Exec>
                  </Actions>
                </Task>
                """;
    }

}
