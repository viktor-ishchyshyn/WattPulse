using WattPulse.Models;
using WattPulse.Services;
using Xunit;

namespace WattPulse.Tests;

public sealed class PowerCalculatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 29, 21, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ChargingOnPd_ComputesSystemAndPdInputCorrectly()
    {
        var calc = new PowerCalculator();
        var config = new AppConfig { BaseSystemOffset = 10.0, PdLimitWatts = 65.0 };

        var snapshot = new HardwareSnapshot
        {
            Timestamp = T0,
            IsAcOnline = true,
            CpuPowerWatts = 18.0,
            GpuPowerWatts = 10.0,
            BatteryChargeRateWatts = 20.0,
            BatteryDischargeRateWatts = 0.0,
            BatteryLevelPercent = 72.0
        };

        var status = calc.Compute(snapshot, config);

        Assert.True(status.IsAcOnline);
        Assert.Equal(38.0, status.SystemPowerWatts); // 18 + 10 + 10
        Assert.Equal(58.0, status.PdInputWatts);     // 38 + 20
        Assert.Equal(20.0, status.NetBatteryWatts);
        Assert.Equal(BatteryFlowState.Charging, status.BatteryState);
        Assert.False(status.IsDischargeAlertActive);
        Assert.False(status.IsNearPdLimit);
        Assert.Null(status.EstimatedTimeToEmpty);
    }

    [Fact]
    public void BalancedBatteryAtChargeCap_ReportsZeroAndYellowState()
    {
        var calc = new PowerCalculator();
        var config = new AppConfig { BaseSystemOffset = 10.0, BatteryBalanceDeadbandWatts = 0.5 };

        var snapshot = new HardwareSnapshot
        {
            Timestamp = T0,
            IsAcOnline = true,
            CpuPowerWatts = 15.0,
            GpuPowerWatts = 0.0,
            BatteryChargeRateWatts = 0.2,
            BatteryDischargeRateWatts = 0.0,
            BatteryLevelPercent = 80.0
        };

        var status = calc.Compute(snapshot, config);

        Assert.Equal(25.0, status.SystemPowerWatts);
        Assert.Equal(25.0, status.PdInputWatts);
        Assert.Equal(0.0, status.NetBatteryWatts);
        Assert.Equal(BatteryFlowState.Balanced, status.BatteryState);
        Assert.False(status.IsHybridDischarging);
        Assert.False(status.IsDischargeAlertActive);
    }

    [Fact]
    public void HybridDischargeOnPd_SubtractsDischargeFromPdInputAndTriggersAlertAfter15Seconds()
    {
        var calc = new PowerCalculator();
        var config = new AppConfig
        {
            BaseSystemOffset = 10.0,
            PdLimitWatts = 65.0,
            DischargeAlertThresholdWatts = 3.0,
            DischargeAlertDelaySeconds = 15.0
        };

        HardwareSnapshot MakeSnapshot(double offsetSeconds, double dischargeW) => new()
        {
            Timestamp = T0.AddSeconds(offsetSeconds),
            IsAcOnline = true,
            CpuPowerWatts = 35.0,
            GpuPowerWatts = 30.0,
            BatteryChargeRateWatts = 0.0,
            BatteryDischargeRateWatts = dischargeW,
            BatteryRemainingEnergyWh = 36.0,
            BatteryLevelPercent = 75.0
        };

        // Total system = 35 + 30 + 10 = 75 W; battery discharging -12 W => PD input = 63 W
        var s0 = calc.Compute(MakeSnapshot(0, 12.0), config);
        Assert.Equal(75.0, s0.SystemPowerWatts);
        Assert.Equal(63.0, s0.PdInputWatts);
        Assert.Equal(-12.0, s0.NetBatteryWatts);
        Assert.Equal(BatteryFlowState.Discharging, s0.BatteryState);
        Assert.True(s0.IsNearPdLimit); // 63 >= 65 * 0.92 (59.8)
        Assert.True(s0.IsHybridDischarging);
        Assert.False(s0.IsDischargeAlertActive);

        // At 14 seconds: still below 15s threshold
        var s14 = calc.Compute(MakeSnapshot(14, 12.0), config);
        Assert.False(s14.IsDischargeAlertActive);

        // At 15 seconds: alert triggers + accurate ETA (~36 Wh / 12 W = 3 hours)
        var s15 = calc.Compute(MakeSnapshot(15, 12.0), config);
        Assert.True(s15.IsDischargeAlertActive);
        Assert.NotNull(s15.EstimatedTimeToEmpty);
        Assert.Equal(3.0, s15.EstimatedTimeToEmpty!.Value.TotalHours, precision: 2);
        Assert.Equal("~3 год", PowerCalculator.FormatTimeRemaining(s15.EstimatedTimeToEmpty));
    }

    [Fact]
    public void HybridDischargeBelowThreshold_ResetsAlertTimer()
    {
        var calc = new PowerCalculator();
        var config = new AppConfig
        {
            DischargeAlertThresholdWatts = 3.0,
            DischargeAlertDelaySeconds = 15.0
        };

        calc.Compute(new HardwareSnapshot
        {
            Timestamp = T0,
            IsAcOnline = true,
            CpuPowerWatts = 30.0,
            GpuPowerWatts = 30.0,
            BatteryDischargeRateWatts = 8.0
        }, config);

        // Drops to 2.5 W (<= 3.0 W) at t=10s -> timer must reset
        var mid = calc.Compute(new HardwareSnapshot
        {
            Timestamp = T0.AddSeconds(10),
            IsAcOnline = true,
            CpuPowerWatts = 25.0,
            GpuPowerWatts = 25.0,
            BatteryDischargeRateWatts = 2.5
        }, config);

        Assert.False(mid.IsHybridDischarging);
        Assert.False(mid.IsDischargeAlertActive);
        Assert.Equal(TimeSpan.Zero, mid.SustainedHybridDischargeDuration);

        // Resumes at t=12s -> only 0s elapsed so far, not 12s!
        var resumed = calc.Compute(new HardwareSnapshot
        {
            Timestamp = T0.AddSeconds(12),
            IsAcOnline = true,
            CpuPowerWatts = 35.0,
            GpuPowerWatts = 30.0,
            BatteryDischargeRateWatts = 10.0
        }, config);

        Assert.True(resumed.IsHybridDischarging);
        Assert.Equal(TimeSpan.Zero, resumed.SustainedHybridDischargeDuration);
        Assert.False(resumed.IsDischargeAlertActive);
    }

    [Fact]
    public void UnpluggedOnBattery_ReportsZeroPdExactSystemAndImpliedOffsetAndNeverTriggersHybridAlert()
    {
        var calc = new PowerCalculator();
        var config = new AppConfig
        {
            BaseSystemOffset = 10.0,
            DischargeAlertThresholdWatts = 3.0,
            DischargeAlertDelaySeconds = 15.0
        };

        var snap1 = new HardwareSnapshot
        {
            Timestamp = T0,
            IsAcOnline = false,
            CpuPowerWatts = 11.0,
            GpuPowerWatts = 0.0,
            BatteryDischargeRateWatts = 19.5,
            BatteryFullChargedEnergyWh = 48.0,
            BatteryLevelPercent = 50.0 // 24 Wh remaining
        };

        var s1 = calc.Compute(snap1, config);
        var s2 = calc.Compute(snap1 with { Timestamp = T0.AddSeconds(30) }, config);

        Assert.False(s2.IsAcOnline);
        Assert.Equal(0.0, s2.PdInputWatts);
        Assert.Equal(19.5, s2.SystemPowerWatts);
        Assert.True(s2.IsUsingBatteryMeasurementForSystem);
        Assert.Equal(8.5, s2.ImpliedOffsetOnBatteryWatts); // 19.5 - 11.0
        Assert.Equal(-19.5, s2.NetBatteryWatts);
        Assert.Equal(BatteryFlowState.Discharging, s2.BatteryState);
        Assert.False(s2.IsHybridDischarging);
        Assert.False(s2.IsDischargeAlertActive);
        Assert.NotNull(s2.EstimatedTimeToEmpty);
        Assert.InRange(s2.EstimatedTimeToEmpty!.Value.TotalMinutes, 70, 76); // 24 / 19.5 * 60 = 73.8 min
    }

    [Fact]
    public void ConvertEnergySensorToWh_HandlesMilliwattHoursAndDirectWh()
    {
        Assert.Equal(38.4, HardwareMonitorService.ConvertEnergySensorToWh(38400.0), precision: 3);
        Assert.Equal(48.0, HardwareMonitorService.ConvertEnergySensorToWh(48.0), precision: 3);
        Assert.Equal(0.0, HardwareMonitorService.ConvertEnergySensorToWh(-10.0));
        Assert.Equal(0.0, HardwareMonitorService.ConvertEnergySensorToWh(double.NaN));
    }

    [Fact]
    public void MissingCpuSensor_StillComputesGpuAndOffsetAndFlagsUnavailable()
    {
        var calc = new PowerCalculator();
        var config = new AppConfig { BaseSystemOffset = 10.0 };

        var snapshot = new HardwareSnapshot
        {
            Timestamp = T0,
            IsAcOnline = true,
            CpuPowerWatts = null,
            GpuPowerWatts = 6.0,
            BatteryChargeRateWatts = 0.0,
            BatteryDischargeRateWatts = 0.0
        };

        var status = calc.Compute(snapshot, config);

        Assert.False(status.IsCpuSensorAvailable);
        Assert.True(status.IsGpuSensorAvailable);
        Assert.Equal(16.0, status.SystemPowerWatts);
        Assert.Equal(16.0, status.PdInputWatts);
    }

    [Fact]
    public void SmoothingWindow_AveragesBriefCpuGpuSpikesAndResetsOnAcChange()
    {
        var calc = new PowerCalculator();
        var config = new AppConfig
        {
            BaseSystemOffset = 10.0,
            SmoothingWindowSeconds = 6.0
        };

        // t=0s: CPU 10, GPU 20 => System = 40
        var s0 = calc.Compute(new HardwareSnapshot
        {
            Timestamp = T0,
            IsAcOnline = true,
            CpuPowerWatts = 10.0,
            GpuPowerWatts = 20.0,
            BatteryChargeRateWatts = 20.0
        }, config);
        Assert.Equal(40.0, s0.SystemPowerWatts);

        // t=2s: brief spike CPU 30, GPU 40 => avg CPU 20, avg GPU 30 => System = 60 (instead of raw 80)
        var s2 = calc.Compute(new HardwareSnapshot
        {
            Timestamp = T0.AddSeconds(2),
            IsAcOnline = true,
            CpuPowerWatts = 30.0,
            GpuPowerWatts = 40.0,
            BatteryChargeRateWatts = 20.0
        }, config);
        Assert.Equal(20.0, s2.CpuPowerWatts);
        Assert.Equal(30.0, s2.GpuPowerWatts);
        Assert.Equal(60.0, s2.SystemPowerWatts);

        // t=10s: old samples (>6s old) expire => reflects current steady state cleanly
        var s10 = calc.Compute(new HardwareSnapshot
        {
            Timestamp = T0.AddSeconds(10),
            IsAcOnline = true,
            CpuPowerWatts = 12.0,
            GpuPowerWatts = 8.0,
            BatteryChargeRateWatts = 0.0
        }, config);
        Assert.Equal(12.0, s10.CpuPowerWatts);
        Assert.Equal(8.0, s10.GpuPowerWatts);
        Assert.Equal(30.0, s10.SystemPowerWatts);
    }

    [Theory]
    [InlineData(null, "—")]
    [InlineData(0.5, "< 1 хв")]
    [InlineData(45.0, "~45 хв")]
    [InlineData(120.0, "~2 год")]
    [InlineData(135.0, "~2 год 15 хв")]
    public void FormatTimeRemaining_FormatsUkrainianReadableStrings(double? minutes, string expected)
    {
        TimeSpan? span = minutes.HasValue ? TimeSpan.FromMinutes(minutes.Value) : null;
        Assert.Equal(expected, PowerCalculator.FormatTimeRemaining(span));
    }
}
