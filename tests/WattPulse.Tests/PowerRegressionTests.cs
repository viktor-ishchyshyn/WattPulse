using WattPulse.Models;
using WattPulse.Services;
using Xunit;

namespace WattPulse.Tests;

public sealed class PowerRegressionTests
{
    private readonly PowerCalculator _calculator = new();
    private readonly AppConfig _config = new();

    private static HardwareSnapshot Sample(int second, double? net, double? wh = 25, bool? ac = true,
        double? cpu = 30, double? gpu = 15) => new()
    {
        Timestamp = DateTimeOffset.UnixEpoch.AddSeconds(second),
        IsAcOnline = ac, CpuPowerWatts = cpu, GpuPowerWatts = gpu,
        BatteryChargeRateWatts = net is { } n ? Math.Max(n, 0) : null,
        BatteryDischargeRateWatts = net is { } d ? Math.Max(-d, 0) : null,
        BatteryRemainingEnergyWh = wh is { } e ? Math.Round(e, 3) : null
    };

    private PowerStatus Read(HardwareSnapshot sample) => _calculator.Compute(sample, _config);

    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(0)]
    public void GenuineChargeOrIdleAfterLoadNeverBorrowsPreviousDischarge(double next)
    {
        for (int t = 0; t <= 120; t += 2)
        {
            var wh = 25 + (Math.Max(t - 10, 0) * next - Math.Min(t, 10) * 24) / 3600;
            var s = Read(Sample(t, t <= 10 ? -24 : next, wh));
            Assert.False(s.IsDischargeAlertActive);
            if (t <= 10) continue;
            Assert.False(s.IsBatterySignCorrected);
            Assert.Equal(next, s.NetBatteryWatts);
            Assert.Equal(55 + next, s.PdInputWatts);
        }
    }

    [Fact]
    public void StoppedDrainDoesNotTriggerSilentDrainAlarm()
    {
        for (int t = 0; t <= 60; t += 2)
        {
            var s = Read(Sample(t, t <= 14 ? -36 : 0, 25 - Math.Min(14, t) * 0.01));
            Assert.False(s.IsDischargeAlertActive);
            if (t > 14) Assert.Equal(0, s.NetBatteryWatts);
        }
    }

    [Theory]
    [InlineData(1, 3.5, true)]
    [InlineData(2, 4, true)]
    [InlineData(2, 5, true)]
    [InlineData(5, 5, true)]
    [InlineData(2, 2, false)]
    [InlineData(2, -5, false)]
    public void DerivesSilentFlowFromMovingEnergy(int interval, double drain, bool expectAlert)
    {
        _config.RefreshIntervalSeconds = interval;
        for (int t = 0; t <= 120; t += interval)
        {
            var s = Read(Sample(t, 0, 25 - t * drain / 3600));
            if (t < 60) continue;
            Assert.True(s.IsBatteryRateEstimated);
            Assert.InRange(s.NetBatteryWatts!.Value, -drain - 0.15, -drain + 0.15);
            Assert.Equal(expectAlert, s.IsDischargeAlertActive);
            Assert.StartsWith("~", PowerDisplay.Battery(s));
        }
    }

    [Theory]
    [InlineData(3.2, true)]
    [InlineData(3.5, true)]
    [InlineData(4.0, true)]
    [InlineData(5.0, true)]
    [InlineData(2.7, false)]
    public void QuantizedCapacityStepsDoNotChatterAroundAlertThreshold(double watts, bool warn)
    {
        // A pack with 12 mWh steps (e.g. ~12 V and a 1 mAh reporting increment).
        for (int t = 0; t <= 180; t += 2)
        {
            double wh = 25 - Math.Floor(watts * t / 3600 / 0.012) * 0.012;
            var s = Read(Sample(t, 0, wh));
            if (t >= 100)
            {
                Assert.Equal(warn, s.IsDischargeAlertActive);
                Assert.InRange(-s.NetBatteryWatts!.Value, watts - 0.5, watts + 0.5);
            }
        }
    }

    [Fact]
    public void OffGridPositiveRateAndUnknownSourceDoNotCauseHybridAlert()
    {
        for (int t = 0; t < 30; t += 2)
        {
            var s = Read(Sample(t, 18.5, 20 - t * 18.5 / 3600, false));
            Assert.Equal(-18.5, s.NetBatteryWatts);
            Assert.Equal(18.5, s.SystemPowerWatts);
            Assert.Equal(0, s.PdInputWatts);
            Assert.True(s.IsBatterySignCorrected);
            Assert.False(s.IsDischargeAlertActive);
        }
        var unknown = Read(Sample(30, -20, ac: null));
        Assert.Null(unknown.PdInputWatts);
        Assert.False(unknown.IsHybridDischarging);
    }

    [Fact]
    public void DerivedRateExpiresOnPlateau()
    {
        for (int t = 0; t < 90; t += 2)
        {
            var s = Read(Sample(t, null, 25 - Math.Min(40, t) * 5 / 3600.0));
            if (t == 40) Assert.True(s.IsDischargeAlertActive);
            if (t >= 60) Assert.Null(s.NetBatteryWatts);
        }
    }

    [Fact]
    public void OneCapacityStepAndSmallOscillationsAreInsufficientEvidence()
    {
        for (int t = 0; t <= 80; t += 2)
        {
            var s = Read(Sample(t, 12, (t < 10 ? 25 : 24.94) + (t < 30 ? 0 : t % 4 * 0.001)));
            Assert.Equal(12, s.NetBatteryWatts);
            Assert.False(s.IsBatterySignCorrected);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public void ConstantInputAcrossLoadAndDirectionSteps(int interval)
    {
        _config.RefreshIntervalSeconds = interval;
        for (int i = 0; i < 16; i++)
        {
            var (cpu, gpu) = (i % 8) switch { < 4 => (20, 10), 4 => (25, 20), 5 => (30, 40), _ => (40, 45) };
            var net = 65 - cpu - gpu - 10;
            var s = Read(Sample(i * interval, net, 25, true, cpu, gpu));
            Assert.Equal(65, s.PdInputWatts);
            Assert.True(s.IsNearPdLimit);
            Assert.Equal(Math.Sign(net), Math.Sign(s.NetBatteryWatts!.Value));
        }
    }

    [Fact]
    public void GpuDropoutCannotPolluteFollowingMeasurements()
    {
        Assert.Equal(65, Read(Sample(0, -15, gpu: 40)).PdInputWatts);
        var missing = Read(Sample(2, -15, gpu: null));
        Assert.Null(missing.SystemPowerWatts);
        Assert.Null(missing.PdInputWatts);
        Assert.Contains("GPU —", PowerDisplay.Components(missing));
        Assert.Equal(65, Read(Sample(4, -15, gpu: 40)).PdInputWatts);
        var integrated = Read(Sample(6, 0, gpu: null) with { RequiresGpuPower = false });
        Assert.Equal(40, integrated.PdInputWatts);
        Assert.Null(PowerDisplay.MissingData(integrated));
    }

    [Fact]
    public void MissingDataIsNotZeroAndAcIsNotGuessed()
    {
        var s = Read(Sample(0, null, null, true, null, null));
        Assert.Null(s.NetBatteryWatts);
        Assert.Null(s.SystemPowerWatts);
        Assert.Null(s.PdInputWatts);
        Assert.Equal(BatteryFlowState.Unknown, s.BatteryState);
        Assert.Equal("—", PowerDisplay.Battery(s));
        Assert.False(s.IsNearPdLimit);
        s = Read(Sample(2, 5, ac: null));
        Assert.Null(s.IsAcOnline);
        Assert.Null(s.PdInputWatts);
        s = Read(Sample(4, null, null, false) with { WindowsEstimatedRunTimeSeconds = 7200 });
        Assert.Equal(TimeSpan.FromHours(2), s.EstimatedTimeToEmpty);
        Assert.Equal(0, s.PdInputWatts);
        Assert.Null(Read(Sample(6, -100)).PdInputWatts);
        Assert.Null(Read(Sample(8, double.NaN, cpu: double.PositiveInfinity)).SystemPowerWatts);
    }

    [Fact]
    public void FlagWithoutRateStillShowsDirection()
    {
        var s = Read(Sample(0, 0) with { BatteryDirectionHint = BatteryFlowState.Discharging });
        Assert.Equal("↓ —", PowerDisplay.Battery(s));
        Assert.Null(s.PdInputWatts);
        Assert.False(s.IsDischargeAlertActive);
    }

    [Fact]
    public void CalibrationRequiresStableCompleteDirectSamples()
    {
        for (int t = 0; t <= 40; t += 2)
        {
            var (cpu, gpu) = t < 8 ? (10, 5) : (25, 30);
            var s = Read(Sample(t, -(cpu + gpu + 10), 25, false, cpu, gpu));
            if (t < 24) Assert.Null(s.ImpliedOffsetOnBatteryWatts);
            if (t >= 32) Assert.Equal(10, s.ImpliedOffsetOnBatteryWatts);
        }
        Assert.Null(Read(Sample(42, -65, ac: false, gpu: null)).ImpliedOffsetOnBatteryWatts);
        Assert.Null(Read(Sample(44, -65, ac: false)).ImpliedOffsetOnBatteryWatts);
        Assert.Null(Read(Sample(46, -12, ac: false)).ImpliedOffsetOnBatteryWatts);
    }

    [Fact]
    public void RuntimesDoNotMixAcAndBatterySamples()
    {
        _config.RefreshIntervalSeconds = 5;
        for (int t = 0; t < 35; t += 5) Read(Sample(t, -40, 20, false));
        for (int t = 35; t <= 50; t += 5)
        {
            var s = Read(Sample(t, -5, 20, true));
            Assert.Equal(TimeSpan.FromHours(4), s.EstimatedTimeToEmpty);
            Assert.Equal(t == 50, s.IsDischargeAlertActive);
        }
        Assert.Equal(TimeSpan.FromMinutes(30), Read(Sample(55, -40, 20, false)).EstimatedTimeToEmpty);
    }

    [Fact]
    public void DiscontinuitiesAndPolicyChangesRestartDrainTimer()
    {
        Read(Sample(0, -7));
        Assert.False(Read(Sample(600, -7)).IsDischargeAlertActive);
        Assert.Equal(TimeSpan.Zero, Read(Sample(44, -7)).SustainedHybridDischargeDuration);
        for (int t = 46; t <= 58; t += 2) Read(Sample(t, -7));
        _config.DischargeAlertThresholdWatts = 6;
        Assert.False(Read(Sample(60, -7)).IsDischargeAlertActive);
        Assert.Equal(TimeSpan.Zero, Read(Sample(62, -7) with { BatterySetId = "other" }).SustainedHybridDischargeDuration);
        Assert.Equal(TimeSpan.Zero, Read(Sample(64, null)).SustainedHybridDischargeDuration);
    }

    [Fact]
    public void DeadbandCannotHideAnAlertAndAlertDoesNotAssertAnOverload()
    {
        _config.BatteryBalanceDeadbandWatts = 5;
        for (int t = 0; t <= 16; t += 2)
        {
            var s = Read(Sample(t, -4, 20, true, 15, 5));
            Assert.Equal(-4, s.NetBatteryWatts);
            Assert.Equal(BatteryFlowState.Discharging, s.BatteryState);
            Assert.Equal(26, s.PdInputWatts);
            Assert.False(s.IsNearPdLimit);
            Assert.Equal(t >= 15, s.IsDischargeAlertActive);
            Assert.DoesNotContain("limit", PowerDisplay.AlertMessage(s, "en"));
            Assert.DoesNotContain("ліміт", PowerDisplay.AlertMessage(s, "uk"));
        }
    }

    [Theory]
    [InlineData("flicker")]
    [InlineData("noise")]
    [InlineData("underreport")]
    public void DetectsRealDischargeAcrossFlickerNoiseAndUnderReporting(string scenario)
    {
        bool alerted = false;
        for (int t = 0; t <= 180; t += 2)
        {
            double raw = scenario switch
            {
                "flicker" => (t / 2) % 2 == 0 ? 0.0 : -5.0,
                "noise" => (t / 2) % 2 == 0 ? 0.1 : -0.1,
                _ => -1.0
            };
            double wh = 25.0 - t * 5.0 / 3600.0;
            var s = Read(Sample(t, raw, wh, ac: true, cpu: 35, gpu: 25));
            if (s.IsDischargeAlertActive) alerted = true;
            if (t >= 90)
            {
                Assert.True(s.IsDischargeAlertActive, $"Expected alert at t={t}s for {scenario}, net={s.NetBatteryWatts}");
                Assert.InRange(s.NetBatteryWatts!.Value, -5.5, -4.5);
            }
        }
        Assert.True(alerted);
    }

    [Fact]
    public void AdaptiveTrendClearsAlertPromptlyAfterLoadDropsFrom25WTo2W()
    {
        double wh = 25.0;
        int? clearedAtAfterDrop = null;
        for (int t = 0; t <= 90; t += 2)
        {
            double drain = t <= 30 ? 25.0 : 2.0;
            if (t > 0) wh -= drain * 2.0 / 3600.0;
            var s = Read(Sample(t, null, wh, ac: true, cpu: 35, gpu: 25));
            if (t == 30) Assert.True(s.IsDischargeAlertActive);
            if (t > 30 && !s.IsDischargeAlertActive && clearedAtAfterDrop is null)
            {
                clearedAtAfterDrop = t - 30;
            }
        }
        Assert.NotNull(clearedAtAfterDrop);
        Assert.InRange(clearedAtAfterDrop!.Value, 2, 16);
    }

    [Fact]
    public void Short10SecondBurstDoesNotTrigger15SecondAlertAfterLoadDrops()
    {
        double wh = 25.0;
        for (int t = 0; t <= 60; t += 2)
        {
            double drain = t <= 10 ? 25.0 : 2.0;
            if (t > 0) wh -= drain * 2.0 / 3600.0;
            var s = Read(Sample(t, null, wh, ac: true, cpu: 35, gpu: 25));
            Assert.False(s.IsDischargeAlertActive, $"False alert triggered at t={t}s (net={s.NetBatteryWatts})");
        }
    }

    [Fact]
    public void ControllerDirectionHintSwitchingToChargingImmediatelyClearsInferredDischarge()
    {
        double wh = 25.0;
        for (int t = 0; t <= 30; t += 2)
        {
            bool charging = t >= 22;
            if (!charging && t > 0) wh -= 21.6 * 2.0 / 3600.0;
            if (t >= 28) wh += 10.0 * 2.0 / 3600.0;
            var snap = Sample(t, 0, wh, ac: true, cpu: 30, gpu: 25) with
            {
                BatteryDirectionHint = charging ? BatteryFlowState.Charging : BatteryFlowState.Discharging
            };
            var s = Read(snap);
            if (t == 20)
            {
                Assert.True(s.NetBatteryWatts < -18);
                Assert.Equal(BatteryFlowState.Discharging, s.BatteryState);
            }
            if (charging)
            {
                Assert.False(s.IsDischargeAlertActive, $"Alert active while charging at t={t}s");
                Assert.NotEqual(BatteryFlowState.Discharging, s.BatteryState);
                Assert.False(s.NetBatteryWatts < 0, $"Negative battery rate while charging at t={t}s: {s.NetBatteryWatts}");
            }
        }
    }

    [Fact]
    public void Coarse24mWhCapacityStepsDetectSlow4WDischarge()
    {
        for (int t = 0; t <= 180; t += 2)
        {
            double wh = 25.0 - Math.Floor(4.0 * t / 3600.0 / 0.024) * 0.024;
            var s = Read(Sample(t, 0, wh));
            if (t >= 120)
            {
                Assert.True(s.IsBatteryRateEstimated);
                Assert.InRange(-s.NetBatteryWatts!.Value, 3.1, 5.0);
                Assert.True(s.IsDischargeAlertActive);
            }
        }
    }

    [Fact]
    public void ZeroAndMinusFiveFlickerWithDischargingFlagStillDetectsSustainedDrain()
    {
        for (int t = 0; t <= 120; t += 2)
        {
            var snap = Sample(t, t % 4 == 0 ? 0 : -5, 25 - t * 5 / 3600.0, ac: true, cpu: 55, gpu: 5) with
            {
                BatteryDirectionHint = BatteryFlowState.Discharging
            };
            var s = Read(snap);
            if (t < 90) continue;
            Assert.True(s.IsDischargeAlertActive);
            Assert.InRange(s.PdInputWatts!.Value, 64.5, 65.5);
        }
    }

    [Theory]
    [InlineData(30, 4)]
    [InlineData(-25, -2)]
    public void SameDirectionLoadStepKeepsInputConstant(int before, int after)
    {
        for (int t = 0; t <= 90; t += 2)
        {
            int net = t <= 60 ? before : after;
            double wh = 20 + (Math.Min(t, 60) * before + Math.Max(t - 60, 0) * after) / 3600.0;
            double system = 65 - net;
            var snap = Sample(t, net, wh, ac: true, cpu: system - 15, gpu: 5) with
            {
                BatteryDirectionHint = net > 0 ? BatteryFlowState.Charging : BatteryFlowState.Discharging
            };
            var s = Read(snap);
            Assert.True(s.PdInputWatts is >= 64.5 and <= 65.5,
                $"t={t}s, expected 65 W, got {s.PdInputWatts} W, raw net={net}, resolved={s.NetBatteryWatts}");
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(10)]
    [InlineData(12)]
    public void VaryingDynamicLoadCyclesKeepPdInputUnbiased(int cycleSeconds)
    {
        double wh = 20.0;
        var lastTwoMinInputs = new List<double>();
        for (int t = 0; t <= 240; t += 2)
        {
            int net = (t / cycleSeconds) % 2 == 0 ? 30 : 4;
            if (t > 0) wh += net * 2.0 / 3600.0;
            double system = 65 - net;
            var snap = Sample(t, net, wh, ac: true, cpu: system - 15, gpu: 5) with
            {
                BatteryDirectionHint = BatteryFlowState.Charging
            };
            var s = Read(snap);
            Assert.True(s.PdInputWatts is >= 64.5 and <= 65.5,
                $"cycle={cycleSeconds}s, t={t}s: expected 65 W, got {s.PdInputWatts} W (net={s.NetBatteryWatts})");
            if (t >= 120) lastTwoMinInputs.Add(s.PdInputWatts!.Value);
        }

        Assert.InRange(lastTwoMinInputs.Average(), 64.8, 65.2);
    }

    [Fact]
    public void UnpluggedDirectDrawRemainsAccurateImmediatelyAfterLoadFalls()
    {
        for (int t = 0; t <= 90; t += 2)
        {
            int draw = t <= 60 ? 60 : 15;
            double wh = 25 - (Math.Min(t, 60) * 60 + Math.Max(t - 60, 0) * 15) / 3600.0;
            var snap = Sample(t, -draw, wh, ac: false, cpu: draw - 15, gpu: 5) with
            {
                BatteryDirectionHint = BatteryFlowState.Discharging
            };
            var s = Read(snap);
            Assert.Equal((double)draw, s.SystemPowerWatts);
        }
    }

    [Fact]
    public void SixSecondBurstsDoNotMeetFifteenConsecutiveSecondsOfDrain()
    {
        double wh = 25.0;
        for (int t = 0; t <= 240; t += 2)
        {
            int net = (t / 6) % 2 == 0 ? -10 : -2;
            if (t > 0) wh += net * 2.0 / 3600.0;
            double system = 65 - net;
            var snap = Sample(t, net, wh, ac: true, cpu: system - 15, gpu: 5) with
            {
                BatteryDirectionHint = BatteryFlowState.Discharging
            };
            var s = Read(snap);
            Assert.False(s.IsDischargeAlertActive, $"Unexpected alert at {t}s, net={s.NetBatteryWatts}");
        }
    }

    [Fact]
    public void FinalCapacityStepAtStopDoesNotStartANewAlert()
    {
        for (int t = 0; t <= 60; t += 2)
        {
            int net = t <= 14 ? -6 : 0;
            double wh = 25 - 0.012 * Math.Floor(Math.Min(t, 14.5) * 6 / 43.2);
            double system = 65 - net;
            var snap = Sample(t, net, wh, ac: true, cpu: system - 15, gpu: 5) with
            {
                BatteryDirectionHint = net < 0 ? BatteryFlowState.Discharging : BatteryFlowState.Unknown
            };
            var s = Read(snap);
            Assert.False(s.IsDischargeAlertActive, $"Unexpected alert at {t}s, net={s.NetBatteryWatts}");
        }
    }

    [Fact]
    public void SignedRateWithoutFlagsDoesNotInvertAfterIntermediateZero()
    {
        for (int t = 0; t <= 40; t += 2)
        {
            int net = t <= 14 ? -10 : t == 16 ? 0 : 6;
            double wh = 25 - 0.012 * Math.Floor(Math.Min(t, 14) * 10 / 43.2)
                           + 0.012 * Math.Floor(Math.Max(t - 16, 0) * 6 / 43.2);
            double system = 65 - net;
            var s = Read(Sample(t, net, wh, ac: true, cpu: system - 15, gpu: 5));
            if (t > 16) Assert.NotEqual(BatteryFlowState.Discharging, s.BatteryState);
        }
    }

    [Fact]
    public void WrongSignAndUnderreportedMagnitudeDoNotHideSustainedFiveWattDrain()
    {
        bool alerted = false;
        for (int t = 0; t <= 180; t += 2)
        {
            var snap = Sample(t, 1, 25 - 5 * t / 3600.0, ac: true, cpu: 55, gpu: 5) with
            {
                BatteryDirectionHint = BatteryFlowState.Charging
            };
            var s = Read(snap);
            alerted |= s.IsDischargeAlertActive;
        }
        Assert.True(alerted, "No alert for 180 s of 5 W discharge");
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(0)]
    public void FourSecondBurstsBetweenTenWattsAndRestNeverTriggerFalseAlertOrPdBias(int restingWatts)
    {
        double energyUsedWs = 0;
        for (int t = 0; t <= 120; t += 2)
        {
            int net = (t / 4) % 2 == 0 ? -10 : restingWatts;
            double wh = 25 - Math.Round(energyUsedWs / 3.6) / 1000.0;
            double system = 65 - net;
            var snap = Sample(t, net, wh, ac: true, cpu: system - 15, gpu: 5) with
            {
                BatteryDirectionHint = net < 0 ? BatteryFlowState.Discharging : BatteryFlowState.Unknown
            };
            var s = Read(snap);
            Assert.False(s.IsDischargeAlertActive, $"False alert at t={t}s (net={s.NetBatteryWatts})");
            Assert.InRange(s.PdInputWatts!.Value, 64.5, 65.5);
            energyUsedWs -= net * 2;
        }
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(-2, 1)]
    [InlineData(-2, 12)]
    [InlineData(-2, 24)]
    [InlineData(2, 1)]
    [InlineData(2, 12)]
    [InlineData(2, 24)]
    public void QuantizedUnderReportingAtTwoToOneBoundaryStillAlerts(int reported, int stepMWh)
    {
        var hint = reported > 0 ? BatteryFlowState.Charging : BatteryFlowState.Discharging;
        bool alerted = false;
        for (int t = 0; t <= 600; t += 2)
        {
            double steps = Math.Floor(t * 4.0 / (stepMWh * 3.6) + 0.5);
            var snap = Sample(t, reported, 25 - steps * stepMWh / 1000.0, ac: true, cpu: 54, gpu: 5) with
            {
                BatteryDirectionHint = hint
            };
            var s = Read(snap);
            if (s.IsDischargeAlertActive)
            {
                alerted = true;
                break;
            }
        }
        Assert.True(alerted, $"No alert in 600 s for reported={reported} W, step={stepMWh} mWh");
    }

    [Theory]
    [InlineData(12)]
    [InlineData(16)]
    public void InvertedUnderReportedReadingSurvivesPeriodicMissingRateSamples(int gapEverySeconds)
    {
        bool alerted = false;
        for (int t = 0; t <= 240; t += 2)
        {
            double? raw = t % gapEverySeconds == 0 ? null : 1.0;
            double wh = 25 - Math.Round(5 * t / 3.6) / 1000.0;
            var snap = Sample(t, raw, wh, ac: true, cpu: 55, gpu: 5) with
            {
                BatteryDirectionHint = BatteryFlowState.Charging
            };
            var s = Read(snap);
            if (s.IsDischargeAlertActive)
            {
                alerted = true;
                break;
            }
        }
        Assert.True(alerted, $"No alert with missing rate every {gapEverySeconds} s");
    }
}
