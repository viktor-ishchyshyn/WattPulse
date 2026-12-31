using System.Reflection;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using WattPulse.Models;
using WattPulse.Services;
using WattPulse.Views;
using Xunit;

namespace WattPulse.Tests;

[CollectionDefinition("Desktop", DisableParallelization = true)]
public sealed class DesktopCollection;

[Collection("Desktop")]
public sealed class IntegrationRegressionTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("WattPulseTests_").FullName;
    private string ConfigPath => Path.Combine(_temp, "config.json");
    public void Dispose() => Directory.Delete(_temp, true);

    [Fact]
    public void CorruptJsonIsPreservedAndFailedSaveIsNotApplied()
    {
        File.WriteAllText(ConfigPath, "{missing");
        using var config = new ConfigService(ConfigPath);
        config.LoadOrCreate();
        Assert.Equal("{missing", File.ReadAllText(config.RecoveredConfigPath!));
        Assert.Equal(65, config.Current.PdLimitWatts);
        using var held = File.Open(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var edited = config.Current;
        edited.PdLimitWatts = 100;
        var error = Record.Exception(() => config.Save(edited));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.Equal(65, config.Current.PdLimitWatts);
        Assert.Empty(Directory.GetFiles(_temp, "*.tmp"));
    }

    [Fact]
    public void BadManualEditIsPreservedBeforeAnotherSave()
    {
        using var config = new ConfigService(ConfigPath);
        var initial = config.LoadOrCreate();
        File.WriteAllText(ConfigPath, "{incomplete");
        config.Save(initial with { PdLimitWatts = 100 });
        Assert.Equal("{incomplete", File.ReadAllText(config.RecoveredConfigPath!));
        Assert.Equal(100, config.LoadOrCreate().PdLimitWatts);
    }

    [Fact]
    public async Task HotReloadRespectsEditsImmediatelyAfterAppSave()
    {
        using var config = new ConfigService(ConfigPath);
        var initial = config.LoadOrCreate();
        config.StartWatching();
        var changed = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        config.ConfigChanged += (_, value) =>
        {
            if (value.PdLimitWatts == 120) changed.TrySetResult(value.PdLimitWatts);
        };
        config.Save(initial with { PdLimitWatts = 100 });
        File.WriteAllText(ConfigPath, "{\"PdLimitWatts\":120}");
        Assert.Equal(120, await changed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(120, config.Current.PdLimitWatts);
    }

    [Fact]
    public void ConflictingHotkeyRetainsOriginalUntilSuccessfulSwap()
    {
        var registered = new Dictionary<int, HotkeyBinding>();
        var keys = new HotkeyRegistration((id, k) => k.ConfigString != "F4" && registered.TryAdd(id, k),
            id => registered.Remove(id));
        HotkeyParser.TryParse("Alt+W", out var original);
        HotkeyParser.TryParse("F4", out var busy);
        HotkeyParser.TryParse("Ctrl+K", out var next);
        Assert.True(keys.TrySet(original));
        Assert.False(keys.TrySet(busy));
        Assert.Equal(original, Assert.Single(registered).Value);
        Assert.Equal(original, keys.Binding);
        Assert.True(keys.TrySet(next));
        Assert.Equal(next, Assert.Single(registered).Value);
        Assert.True(keys.TrySet(HotkeyBinding.Disabled));
        Assert.Empty(registered);
    }

    private sealed class FakeTasks : IStartupTasks
    {
        public Dictionary<string, string> Jobs { get; } = [];
        public int Reads { get; private set; }
        public string? Read(string name) { Reads++; return Jobs.GetValueOrDefault(name); }
        public void Register(string name, string xml, string user) => Jobs[name] = xml;
        public void Delete(string name) => Jobs.Remove(name);
    }

    [Fact]
    public void StartupIsCachedScopedAndOnlyMigratesItsOwnLegacyTask()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var fake = new FakeTasks();
        var portable = Path.Combine(_temp, "WattPulse-v1.2.0-win-x64-portable.exe");
        var installed = Path.Combine(Directory.CreateDirectory(Path.Combine(_temp, "Installed")).FullName, "WattPulse.exe");
        File.WriteAllText(portable, "");
        File.WriteAllText(installed, "");
        var first = new StartupService(portable, () => fake);
        var second = new StartupService(installed, () => fake);
        Assert.NotEqual(first.TaskName, second.TaskName);
        fake.Jobs["WattPulse"] = StartupService.BuildTaskXml(installed, _temp, identity.Name);
        Assert.False(first.Refresh());
        Assert.True(second.Refresh());
        var count = fake.Reads;
        for (int i = 0; i < 100; i++) Assert.True(second.CachedEnabled);
        Assert.Equal(count, fake.Reads);

        Assert.True(first.SetEnabled(true).Success);
        Assert.Contains("WattPulse", fake.Jobs.Keys);
        Assert.True(second.SetEnabled(true).Success);
        Assert.DoesNotContain("WattPulse", fake.Jobs.Keys);
        Assert.Equal(2, fake.Jobs.Count);
        Assert.True(second.SetEnabled(false).Success);
        Assert.True(first.Refresh());
        Assert.False(second.Refresh());
        Assert.Single(fake.Jobs);

        fake.Jobs[first.TaskName] = StartupService.BuildTaskXml(installed, _temp, identity.Name);
        Assert.False(first.Refresh());
        Assert.False(first.SetEnabled(true).Success);
        first.SetEnabled(false);
        Assert.Single(fake.Jobs);
    }

    [Theory]
    [InlineData(-1922, -10, 200, 90, true, -1914, 6)]
    [InlineData(-110, 1040, 200, 90, false, -200, 950)]
    [InlineData(30, 32, 200, 90, true, -206, 32)]
    [InlineData(-800, 18, 2200, 2000, true, -1920, 0)]
    public void SecondaryMonitorClampsAndSnapsWithNegativeOrigin(
        int x, int y, int width, int height, bool snap, int left, int top)
    {
        var area = new Win32Interop.RECT { Left = -1920, Right = 0, Top = 0, Bottom = 1040 };
        var result = Win32Interop.FitToWorkArea(area, new() { X = x, Y = y }, width, height, snap);
        Assert.Equal(left, result.X);
        Assert.Equal(top, result.Y);
    }

    [Fact]
    public void ErrorLogIsBoundedAndThrottlesDuplicates()
    {
        AppLog.Initialize(_temp);
        var path = Path.Combine(_temp, "WattPulse.log");
        File.WriteAllText(path, new string('a', 530_000));
        AppLog.Warn("Test I/O");
        AppLog.Warn("Test I/O");
        Assert.Single(File.ReadLines(path));
        Assert.True(File.Exists(path + ".1"));
        AppLog.Initialize(Path.Combine(Path.GetTempPath(), "WattPulseTestLogs"));
    }

    [Fact]
    public async Task DesktopMissingReadingsRuntimeLanguageAndTrayMerge()
    {
        var original = Assembly.GetEntryAssembly();
        var savedLanguage = LocalizationService.CurrentLanguage;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Assembly.SetEntryAssembly(typeof(App).Assembly);
                var app = new App();
                app.InitializeComponent();
                LocalizationService.CurrentLanguage = "uk";
                using var config = new ConfigService(ConfigPath);
                var cfg = config.LoadOrCreate() with { ToggleHotkey = "None", ShowComponentBreakdown = true };
                config.Save(cfg);
                var startup = new StartupService(Environment.ProcessPath!, () => new FakeTasks());
                startup.Refresh();
                var overlay = new OverlayWindow(cfg);
                var tray = new TrayMenuWindow();
                var calculator = new PowerCalculator();
                var status = calculator.Compute(new HardwareSnapshot { IsAcOnline = true }, cfg);
                overlay.UpdateStatus(status, cfg);
                tray.RefreshContent(status, cfg, true, false, false);
                foreach (var text in new[] { overlay.PdValueText, overlay.SystemValueText, overlay.BatteryValueText,
                             tray.CardPdValue, tray.CardSysValue, tray.CardBatValue })
                    Assert.Equal("—", text.Text);
                Assert.Equal(Visibility.Visible, overlay.SensorHintBanner.Visibility);

                status = calculator.Compute(new HardwareSnapshot
                {
                    IsAcOnline = false, BatteryDischargeRateWatts = 15, BatteryRemainingEnergyWh = 24
                }, cfg);
                overlay.UpdateStatus(status, cfg);
                tray.RefreshContent(status, cfg, true, false, false);
                Assert.Equal(Visibility.Visible, overlay.RuntimeText.Visibility);
                Assert.Contains("1 год 36 хв", overlay.RuntimeText.Text);
                Assert.Contains("1 год 36 хв", tray.DetailSummaryText.Text);
                Assert.Equal("-15 W", overlay.BatteryValueText.Text);

                var settings = new SettingsWindow(config, startup, status, _ => true, _ => { },
                    confirmUnsavedCallback: () => MessageBoxResult.No);
                Assert.False(settings.CalibApplyButton.IsEnabled);
                Assert.False(settings.SaveBtn.IsEnabled);
                Click(settings.LangEnBtn);
                Assert.True(settings.SaveBtn.IsEnabled);
                Assert.Equal("uk", LocalizationService.CurrentLanguage);
                Assert.Equal("Save", settings.SaveBtn.Content);
                settings.Close();
                Assert.Equal("uk", LocalizationService.CurrentLanguage);
                Assert.Equal("uk", config.Current.Language);

                settings = new SettingsWindow(config, startup, status, _ => true, _ => { },
                    confirmUnsavedCallback: () => MessageBoxResult.No);
                settings.OffsetTextBox.Text = "12,5";
                config.Save(cfg with { Language = "en", PdLimitWatts = 100, RefreshIntervalSeconds = 4 });
                settings.ApplyExternal(config.Current);
                Assert.Equal("100", settings.PdLimitTextBox.Text);
                Click(settings.SaveBtn);
                Assert.Equal(100, config.Current.PdLimitWatts);
                Assert.Equal("en", config.Current.Language);
                Assert.Equal(12.5, config.Current.BaseSystemOffset);
                Assert.Equal(4, config.Current.RefreshIntervalSeconds);
                Assert.False(settings.SaveBtn.IsEnabled);
                Assert.Contains("✓", settings.SaveBtn.Content?.ToString());
                settings.Close();
                tray.Close();
                overlay.CloseForShutdown();
                completion.TrySetResult();
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        try
        {
            thread.Start();
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            Assembly.SetEntryAssembly(original);
            LocalizationService.CurrentLanguage = savedLanguage;
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
