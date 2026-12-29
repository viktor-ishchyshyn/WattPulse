using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace WattPulse.Services;

/// <summary>
/// Manages elevated Windows startup via Task Scheduler (RunLevel=HighestAvailable).
/// Standard HKCU\Run registry entries are silently skipped by Windows for requireAdministrator apps.
/// </summary>
public sealed class StartupService
{
    public const string DefaultTaskName = "WattPulse";
    private readonly string _taskName;

    public StartupService(string taskName = DefaultTaskName)
    {
        _taskName = taskName;
    }

    public bool IsEnabled()
    {
        try
        {
            var result = RunSchtasks($"/Query /TN \"{_taskName}\"");
            return result.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public (bool Success, string? ErrorMessage) SetEnabled(bool enable, string? executablePath = null)
    {
        return enable
            ? Enable(executablePath ?? ResolveCurrentExecutablePath())
            : Disable();
    }

    public (bool Success, string? ErrorMessage) Enable(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return (false, "Не знайдено виконуваний файл WattPulse.exe.");
        }

        var workingDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory;
        var userId = GetCurrentUserId();
        var xml = BuildTaskXml(executablePath, workingDirectory, userId);

        var tempXmlPath = Path.Combine(Path.GetTempPath(), $"WattPulse_Task_{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tempXmlPath, xml, Encoding.Unicode);
            var result = RunSchtasks($"/Create /TN \"{_taskName}\" /XML \"{tempXmlPath}\" /F");
            if (result.ExitCode == 0)
            {
                return (true, null);
            }

            var error = string.IsNullOrWhiteSpace(result.StdErr) ? result.StdOut : result.StdErr;
            return (false, $"Не вдалося створити завдання автозапуску: {error.Trim()}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            try
            {
                if (File.Exists(tempXmlPath))
                {
                    File.Delete(tempXmlPath);
                }
            }
            catch
            {
                // Ignore temp cleanup failures.
            }
        }
    }

    public (bool Success, string? ErrorMessage) Disable()
    {
        try
        {
            if (!IsEnabled())
            {
                return (true, null);
            }

            var result = RunSchtasks($"/Delete /TN \"{_taskName}\" /F");
            if (result.ExitCode == 0)
            {
                return (true, null);
            }

            var error = string.IsNullOrWhiteSpace(result.StdErr) ? result.StdOut : result.StdErr;
            return (false, $"Не вдалося видалити завдання автозапуску: {error.Trim()}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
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
                      <WorkingDirectory>{escapedDir}</WorkingDirectory>
                    </Exec>
                  </Actions>
                </Task>
                """;
    }

    private static string ResolveCurrentExecutablePath()
        => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "WattPulse.exe");

    private static string GetCurrentUserId()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.Name;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunSchtasks(string arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdOut = process.StandardOutput.ReadToEnd();
        var stdErr = process.StandardError.ReadToEnd();
        process.WaitForExit(10_000);
        return (process.ExitCode, stdOut, stdErr);
    }
}
