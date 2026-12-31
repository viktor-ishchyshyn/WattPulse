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
}
