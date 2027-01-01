using System.Windows;
using System.Windows.Controls;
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
        var report = await WpfTestHost.RunAsync(async () =>
        {
            Assert.IsNotType<App>(Application.Current);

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
            var rendered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completed = false;

            void FinishAndVerify(string trigger)
            {
                if (completed) return;
                completed = true;
                try
                {
                    log.AppendLine($"{trigger,-10}  Left={w.Left}, Top={w.Top}, Px=({w.PixelPosition?.X},{w.PixelPosition?.Y})");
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
                    rendered.TrySetResult($"{log}FINAL_PX=({px?.X},{px?.Y})");
                }
                catch (Exception ex)
                {
                    rendered.TrySetException(ex);
                }
            }

            w.SourceInitialized += (_, _) =>
                log.AppendLine($"SourceInit: Left={w.Left}, Top={w.Top}, Px=({w.PixelPosition?.X},{w.PixelPosition?.Y})");
            w.Loaded += (_, _) =>
            {
                log.AppendLine($"Loaded:     Left={w.Left}, Top={w.Top}, Px=({w.PixelPosition?.X},{w.PixelPosition?.Y})");
                // On headless Windows Server CI runners without DWM composition, AllowsTransparency windows
                // may not raise ContentRendered promptly; fall back once layout/render idle settles.
                var fallback = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.ApplicationIdle)
                {
                    Interval = TimeSpan.FromMilliseconds(500)
                };
                fallback.Tick += (_, _) =>
                {
                    fallback.Stop();
                    FinishAndVerify("Idle:");
                };
                fallback.Start();
            };
            w.ContentRendered += (_, _) => FinishAndVerify("Rendered:");

            try
            {
                w.Show();
                return await rendered.Task;
            }
            finally
            {
                w.CloseForShutdown();
            }
        }, timeoutSeconds: 15);

        _output.WriteLine(report);
        Assert.Contains("FINAL_PX=(6,6)", report);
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
        Assert.Equal("~37 W", PowerDisplay.SystemDraw(statusCharging));
        Assert.Equal("+20 W", PowerDisplay.Battery(statusCharging));

        var statusMeasuredOnBattery = new PowerStatus
        {
            IsAcOnline = false,
            SystemPowerWatts = 37.4,
            NetBatteryWatts = -37.4,
            BatteryState = BatteryFlowState.Discharging,
            IsUsingBatteryMeasurementForSystem = true
        };
        Assert.Equal("37 W", PowerDisplay.SystemDraw(statusMeasuredOnBattery));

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
        var tempDir = Directory.CreateTempSubdirectory("WattPulsePreview_").FullName;
        try
        {
            await WpfTestHost.RunAsync(() =>
            {
                Assert.IsNotType<App>(Application.Current);

                using var cfgSvc = new ConfigService(Path.Combine(tempDir, "config.json"));
                var saved = cfgSvc.LoadOrCreate() with { OverlayScale = "Normal", OverlayOpacity = 0.88, ToggleHotkey = "None" };
                cfgSvc.Save(saved);

                var startup = new StartupService(Environment.ProcessPath!, () => new DummyTasks());
                startup.Refresh();

                AppConfig? lastPreview = null;
                var previewCleared = false;
                var promptCount = 0;
                var settings = new SettingsWindow(
                    cfgSvc, startup, null, _ => true, _ => { },
                    previewOverlayCallback: p =>
                    {
                        lastPreview = p;
                        if (p is null) previewCleared = true;
                    },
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

                // Close without clicking Save -> prompts user; choosing No discards & clears preview
                settings.Close();
                Assert.Equal(1, promptCount);
                Assert.True(previewCleared);
                Assert.Null(lastPreview);
            });
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SettingsWindow_CloseWithSavePromptYes_SavesAndClosesCleanly()
    {
        var tempDir = Directory.CreateTempSubdirectory("WattPulseCloseSave_").FullName;
        try
        {
            await WpfTestHost.RunAsync(async () =>
            {
                Assert.IsNotType<App>(Application.Current);

                using var cfgSvc = new ConfigService(Path.Combine(tempDir, "config.json"));
                cfgSvc.Save(cfgSvc.LoadOrCreate() with { PdLimitWatts = 65, ToggleHotkey = "None" });

                var startup = new StartupService(Environment.ProcessPath!, () => new DummyTasks());
                startup.Refresh();

                var settings = new SettingsWindow(
                    cfgSvc, startup, null, _ => true, _ => { },
                    confirmUnsavedCallback: () => MessageBoxResult.Yes);

                var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                settings.Closed += (_, _) =>
                {
                    try
                    {
                        Assert.Equal(120, cfgSvc.Current.PdLimitWatts);
                        closed.TrySetResult(true);
                    }
                    catch (Exception ex) { closed.TrySetException(ex); }
                };

                settings.ContentRendered += (_, _) =>
                {
                    settings.PdLimitTextBox.Text = "120";
                    Assert.True(settings.HasUnsavedChanges);
                    settings.Close();
                };

                settings.Show();
                return await closed.Task;
            });
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task OverlayWindow_VisualPreviewPersistsAcrossStatusUpdatesUntilCleared()
    {
        await WpfTestHost.RunAsync(() =>
        {
            Assert.IsNotType<App>(Application.Current);

            var persisted = new AppConfig { ShowComponentBreakdown = false, ToggleHotkey = "None" };
            var overlay = new OverlayWindow(persisted);
            var status = new PowerCalculator().Compute(new HardwareSnapshot
            {
                IsAcOnline = true,
                CpuPowerWatts = 20,
                GpuPowerWatts = 15,
                BatteryChargeRateWatts = 0
            }, persisted);

            overlay.UpdateStatus(status, persisted);
            Assert.Equal(Visibility.Collapsed, overlay.BreakdownText.Visibility);

            overlay.ApplyVisualPreview(persisted with { ShowComponentBreakdown = true });
            Assert.Equal(Visibility.Visible, overlay.BreakdownText.Visibility);

            // Next polling tick with persisted config must NOT erase the live preview.
            overlay.UpdateStatus(status, persisted);
            Assert.Equal(Visibility.Visible, overlay.BreakdownText.Visibility);
            Assert.Contains("CPU 20 W", overlay.BreakdownText.Text);

            // Clearing preview restores persisted visibility.
            overlay.ApplyVisualPreview(null);
            Assert.Equal(Visibility.Collapsed, overlay.BreakdownText.Visibility);

            overlay.CloseForShutdown();
        });
    }

    [Fact]
    public async Task WpfTestHost_TimeoutCoversSynchronousDispatcherWork()
    {
        await WpfTestHost.RunAsync(() => { });
        using var release = new ManualResetEventSlim(false);
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() =>
                WpfTestHost.RunAsync(() => release.Wait(TimeSpan.FromSeconds(5)), timeoutSeconds: 1));
        }
        finally
        {
            release.Set();
            // Ensure the shared STA dispatcher is completely idle before the next test runs.
            await WpfTestHost.RunAsync(() => { });
        }
    }

    private sealed class DummyTasks : IStartupTasks
    {
        public string? Read(string name) => null;
        public void Register(string name, string xml, string user) { }
        public void Delete(string name) { }
    }
}
