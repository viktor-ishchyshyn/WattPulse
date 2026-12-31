using WattPulse.Models;
using WattPulse.Services;
using Xunit;

namespace WattPulse.Tests;

public sealed class ConfigAndStartupTests : IDisposable
{
    private readonly string _tempDir;

    public ConfigAndStartupTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WattPulseTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ConfigService_CreatesDefaultFileAndRoundTripsCustomOffset()
    {
        var path = Path.Combine(_tempDir, "config.json");
        using var service = new ConfigService(path);

        var initial = service.LoadOrCreate();
        Assert.True(File.Exists(path));
        Assert.Equal(10.0, initial.BaseSystemOffset);
        Assert.Equal(65.0, initial.PdLimitWatts);

        initial.BaseSystemOffset = 12.5;
        initial.RefreshIntervalSeconds = 1.5;
        initial.SmoothingWindowSeconds = 8.0;
        initial.Language = "en";
        initial.ToggleHotkey = "Ctrl+Shift+W";
        initial.OverlayScale = "Large";
        initial.OverlayLeft = 1420;
        initial.OverlayTop = 24;
        service.Save(initial);

        using var reloadedService = new ConfigService(path);
        var reloaded = reloadedService.LoadOrCreate();

        Assert.Equal(12.5, reloaded.BaseSystemOffset);
        Assert.Equal(1.5, reloaded.RefreshIntervalSeconds);
        Assert.Equal(8.0, reloaded.SmoothingWindowSeconds);
        Assert.Equal("en", reloaded.Language);
        Assert.Equal("Ctrl+Shift+W", reloaded.ToggleHotkey);
        Assert.Equal("Large", reloaded.OverlayScale);
        Assert.Equal(1420, reloaded.OverlayLeft);
        Assert.Equal(24, reloaded.OverlayTop);
    }

    [Fact]
    public void ConfigService_RecoversFromCorruptJsonAndClampsOutOfRangeValues()
    {
        var path = Path.Combine(_tempDir, "corrupt.json");
        File.WriteAllText(path, "{ invalid json !!!");

        using var service = new ConfigService(path);
        var recovered = service.LoadOrCreate();
        Assert.Equal(10.0, recovered.BaseSystemOffset);

        var extreme = new AppConfig
        {
            BaseSystemOffset = -50.0,
            PdLimitWatts = 999.0,
            RefreshIntervalSeconds = 0.1,
            OverlayOpacity = 0.05
        }.Normalize();

        Assert.Equal(0.0, extreme.BaseSystemOffset);
        Assert.Equal(300.0, extreme.PdLimitWatts);
        Assert.Equal(1.0, extreme.RefreshIntervalSeconds);
        Assert.Equal(0.35, extreme.OverlayOpacity);
    }

    [Fact]
    public void ConfigService_DistinguishesInstalledProgramFilesFromPortableFolder()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Assert.True(ConfigService.IsInstalledProgramFilesDirectory(Path.Combine(pf, "WattPulse")));
        Assert.False(ConfigService.IsInstalledProgramFilesDirectory(@"C:\Tools\WattPulsePortable"));
    }

    [Fact]
    public void StartupService_BuildTaskXml_SetsHighestPrivilegesAndAllowsBatteryStartup()
    {
        var xml = StartupService.BuildTaskXml(
            @"C:\Tools\Watt & Pulse\WattPulse.exe",
            @"C:\Tools\Watt & Pulse",
            @"DESKTOP\Viktor");

        Assert.Contains("<RunLevel>HighestAvailable</RunLevel>", xml);
        Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml);
        Assert.Contains("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", xml);
        Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml);
        Assert.Contains("Watt &amp; Pulse", xml);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}
