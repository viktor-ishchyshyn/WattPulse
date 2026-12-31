using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WattPulse.Models;
using WattPulse.Services;
using WattPulse.Views;
using Xunit;
using Xunit.Abstractions;

namespace WattPulse.Tests;

[Collection("Desktop")]
public sealed class OverlayPositionProbeTests
{
    private readonly ITestOutputHelper _output;
    public OverlayPositionProbeTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task OverlayWindow_PreservesTopLeftSavedPositionAcrossShowLoadedAndUpdates()
    {
        var original = Assembly.GetEntryAssembly();
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Assembly.SetEntryAssembly(typeof(App).Assembly);
                var cfg = new AppConfig
                {
                    OverlayLeft = 4.8,
                    OverlayTop = 4.8,
                    OverlayPixelLeft = 6,
                    OverlayPixelTop = 6,
                    OverlayScale = "Compact",
                    ToggleHotkey = "None"
                };

                var w = new OverlayWindow(cfg);
                var log = new System.Text.StringBuilder();

                w.SourceInitialized += (_, _) =>
                    log.AppendLine($"SourceInit: Left={w.Left}, Top={w.Top}, Px=({w.PixelPosition?.X},{w.PixelPosition?.Y})");
                w.Loaded += (_, _) =>
                    log.AppendLine($"Loaded:     Left={w.Left}, Top={w.Top}, Px=({w.PixelPosition?.X},{w.PixelPosition?.Y})");
                w.ContentRendered += (_, _) =>
                {
                    log.AppendLine($"Rendered:   Left={w.Left}, Top={w.Top}, Px=({w.PixelPosition?.X},{w.PixelPosition?.Y})");
                    var calc = new PowerCalculator();
                    var st = calc.Compute(new HardwareSnapshot
                    {
                        IsAcOnline = true,
                        CpuPowerWatts = 15,
                        GpuPowerWatts = 10,
                        BatteryChargeRateWatts = 0,
                        BatteryDischargeRateWatts = 0,
                        BatteryLevelPercent = 80
                    }, cfg);
                    w.UpdateStatus(st, cfg);
                    w.UpdateLayout();
                    log.AppendLine($"Updated:    Left={w.Left}, Top={w.Top}, Px=({w.PixelPosition?.X},{w.PixelPosition?.Y})");
                    var px = w.PixelPosition;
                    w.CloseForShutdown();
                    Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    tcs.TrySetResult($"{log}FINAL_PX=({px?.X},{px?.Y})");
                };

                w.Show();
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        try
        {
            thread.Start();
            var report = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            _output.WriteLine(report);
            Assert.Contains("FINAL_PX=(6,6)", report);
        }
        finally
        {
            Assembly.SetEntryAssembly(original);
        }
    }

    [Fact]
    public void PowerDisplay_FormatsWholeWattsWithoutDecimalsOrNegativeZero()
    {
        Assert.Equal("~58 W", PowerDisplay.Watts(57.6, estimate: true));
        Assert.Equal("38 W", PowerDisplay.Watts(37.5, estimate: false));
        Assert.Equal("0 W", PowerDisplay.Watts(-0.2, estimate: false));
        Assert.Equal("—", PowerDisplay.Watts(null, estimate: true));

        var statusCharging = new PowerStatus { IsAcOnline = true, PdInputWatts = 57.8, SystemPowerWatts = 37.4, NetBatteryWatts = 20.4, BatteryState = BatteryFlowState.Charging };
        Assert.Equal("~58 W", PowerDisplay.Input(statusCharging));
        Assert.Equal("37 W", PowerDisplay.SystemDraw(statusCharging));
        Assert.Equal("+20 W", PowerDisplay.Battery(statusCharging));

        var statusSmallNeg = new PowerStatus { NetBatteryWatts = -0.3, BatteryState = BatteryFlowState.Discharging };
        Assert.Equal("0 W", PowerDisplay.Battery(statusSmallNeg));
    }

    [Fact]
    public void MildNegativePdResidualClampsToZeroWhileLargeInconsistencyIsNull()
    {
        var calc = new PowerCalculator();
        var cfg = new AppConfig { BaseSystemOffset = 10.0, SmoothingWindowSeconds = 0.0 };

        // System = 30 + 10 = 40 W, battery discharge = -42 W => -2 W residual (within offset tolerance) => clamps to 0 W
        var mild = calc.Compute(new HardwareSnapshot
        {
            Timestamp = DateTimeOffset.UnixEpoch,
            IsAcOnline = true,
            CpuPowerWatts = 20,
            GpuPowerWatts = 10,
            BatteryDischargeRateWatts = 42
        }, cfg);
        Assert.Equal(0.0, mild.PdInputWatts);

        // System = 40 W, battery discharge = -80 W => -40 W (physically impossible) => null
        var wild = calc.Compute(new HardwareSnapshot
        {
            Timestamp = DateTimeOffset.UnixEpoch.AddSeconds(2),
            IsAcOnline = true,
            CpuPowerWatts = 20,
            GpuPowerWatts = 10,
            BatteryDischargeRateWatts = 80
        }, cfg);
        Assert.Null(wild.PdInputWatts);
    }

    [Fact]
    public async Task SettingsWindow_PreviewsOverlayLiveAndRevertsUnsavedChangesOnClose()
    {
        var original = Assembly.GetEntryAssembly();
        var tempDir = Directory.CreateTempSubdirectory("WattPulsePreview_").FullName;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Assembly.SetEntryAssembly(typeof(App).Assembly);
                using var cfgSvc = new ConfigService(Path.Combine(tempDir, "config.json"));
                var saved = cfgSvc.LoadOrCreate() with { OverlayScale = "Normal", OverlayOpacity = 0.88, ToggleHotkey = "None" };
                cfgSvc.Save(saved);

                var startup = new StartupService(Environment.ProcessPath!, () => new DummyTasks());
                startup.Refresh();

                AppConfig? lastPreview = null;
                var promptCount = 0;
                var settings = new SettingsWindow(
                    cfgSvc, startup, null, _ => true, _ => { },
                    previewOverlayCallback: p => lastPreview = p,
                    confirmUnsavedCallback: () =>
                    {
                        promptCount++;
                        return MessageBoxResult.No;
                    });

                Assert.False(settings.SaveBtn.IsEnabled);
                Assert.False(settings.HasUnsavedChanges);

                // Click Large -> immediate live preview + Save button lights up
                settings.ScaleLargeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(settings.SaveBtn.IsEnabled);
                Assert.True(settings.HasUnsavedChanges);
                Assert.NotNull(lastPreview);
                Assert.Equal("Large", lastPreview!.OverlayScale);
                Assert.Equal("Normal", cfgSvc.Current.OverlayScale);

                // Close without clicking Save -> prompts user; choosing No discards & reverts preview to "Normal"
                settings.Close();
                Assert.Equal(1, promptCount);
                Assert.Equal("Normal", lastPreview!.OverlayScale);
                tcs.TrySetResult();
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        try
        {
            thread.Start();
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            Assembly.SetEntryAssembly(original);
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class DummyTasks : IStartupTasks
    {
        public string? Read(string name) => null;
        public void Register(string name, string xml, string user) { }
        public void Delete(string name) { }
    }
}
