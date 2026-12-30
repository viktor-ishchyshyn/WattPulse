using WattPulse.Models;

namespace WattPulse.Services;

/// <summary>
/// Pure, stateful power calculation with moving-average CPU/GPU smoothing and hybrid-discharge alert tracker.
/// </summary>
public sealed class PowerCalculator
{
    private const int DischargeSmoothingWindow = 8;
    private const double MaxValidRuntimeHours = 99.0;

    private readonly record struct PowerSample(DateTimeOffset Timestamp, double CpuW, double GpuW);

    private readonly Queue<PowerSample> _componentWindow = new();
    private readonly Queue<double> _recentDischargeWatts = new();
    private DateTimeOffset? _hybridDischargeStartUtc;
    private bool? _lastAcOnline;

    public void Reset()
    {
        _componentWindow.Clear();
        _recentDischargeWatts.Clear();
        _hybridDischargeStartUtc = null;
        _lastAcOnline = null;
    }

    public PowerStatus Compute(HardwareSnapshot snapshot, AppConfig config)
    {
        var cfg = config.Normalize();

        var rawCpuW = SanitizeNonNegative(snapshot.CpuPowerWatts);
        var rawGpuW = SanitizeNonNegative(snapshot.GpuPowerWatts);

        var chargeRateW = SanitizeNonNegative(snapshot.BatteryChargeRateWatts);
        var dischargeRateW = SanitizeNonNegative(snapshot.BatteryDischargeRateWatts);

        var rawNetBatteryW = chargeRateW - dischargeRateW;
        var isAcOnline = snapshot.IsAcOnline ?? (chargeRateW > cfg.BatteryBalanceDeadbandWatts);

        // Reset smoothing buffer immediately when power source changes (plugged <-> unplugged).
        if (_lastAcOnline.HasValue && _lastAcOnline.Value != isAcOnline)
        {
            _componentWindow.Clear();
        }
        _lastAcOnline = isAcOnline;

        var (cpuW, gpuW) = ApplyComponentSmoothing(snapshot.Timestamp, rawCpuW, rawGpuW, cfg.SmoothingWindowSeconds);

        var batteryState = ClassifyBatteryFlow(rawNetBatteryW, cfg.BatteryBalanceDeadbandWatts);
        var netBatteryW = batteryState == BatteryFlowState.Balanced ? 0.0 : rawNetBatteryW;

        double systemPowerW;
        double pdInputW;
        double? impliedOffsetOnBatteryW = null;
        var usingBatteryMeasurementForSystem = false;

        var estimatedSystemW = cpuW + gpuW + cfg.BaseSystemOffset;

        if (isAcOnline)
        {
            systemPowerW = estimatedSystemW;
            pdInputW = Math.Max(0.0, systemPowerW + netBatteryW);
        }
        else
        {
            pdInputW = 0.0;
            if (dischargeRateW > 0.5)
            {
                systemPowerW = dischargeRateW;
                usingBatteryMeasurementForSystem = true;
                if (snapshot.IsCpuSensorAvailable)
                {
                    impliedOffsetOnBatteryW = Math.Max(0.0, dischargeRateW - (cpuW + gpuW));
                }
            }
            else
            {
                systemPowerW = estimatedSystemW;
            }
        }

        // Track sustained battery discharge while plugged into AC / USB-C PD.
        var activeDischargeW = Math.Max(0.0, -rawNetBatteryW);
        var isHybridDischarging = isAcOnline && activeDischargeW > cfg.DischargeAlertThresholdWatts;

        TimeSpan sustainedDuration;
        if (isHybridDischarging)
        {
            if (_hybridDischargeStartUtc is null || snapshot.Timestamp < _hybridDischargeStartUtc.Value)
            {
                _hybridDischargeStartUtc = snapshot.Timestamp;
            }

            sustainedDuration = snapshot.Timestamp - _hybridDischargeStartUtc.Value;
        }
        else
        {
            _hybridDischargeStartUtc = null;
            sustainedDuration = TimeSpan.Zero;
        }

        var isDischargeAlertActive = isHybridDischarging
            && sustainedDuration.TotalSeconds >= cfg.DischargeAlertDelaySeconds;

        // Smooth discharge rate for stable ETA estimation.
        TimeSpan? estimatedTimeToEmpty = null;
        if (batteryState == BatteryFlowState.Discharging && activeDischargeW > 0.5)
        {
            _recentDischargeWatts.Enqueue(activeDischargeW);
            while (_recentDischargeWatts.Count > DischargeSmoothingWindow)
            {
                _recentDischargeWatts.Dequeue();
            }

            var avgDischargeW = ComputeAverage(_recentDischargeWatts);
            estimatedTimeToEmpty = CalculateTimeToEmpty(snapshot, isAcOnline, avgDischargeW);
        }
        else
        {
            _recentDischargeWatts.Clear();
        }

        var isNearPdLimit = isAcOnline && pdInputW >= cfg.PdLimitWatts * 0.92;

        return new PowerStatus
        {
            Timestamp = snapshot.Timestamp,
            IsAcOnline = isAcOnline,
            PdInputWatts = Math.Round(pdInputW, 1),
            SystemPowerWatts = Math.Round(systemPowerW, 1),
            NetBatteryWatts = Math.Round(netBatteryW, 1),
            BatteryState = batteryState,
            CpuPowerWatts = Math.Round(cpuW, 1),
            GpuPowerWatts = Math.Round(gpuW, 1),
            ConfiguredOffsetWatts = cfg.BaseSystemOffset,
            ImpliedOffsetOnBatteryWatts = impliedOffsetOnBatteryW is { } imp ? Math.Round(imp, 1) : null,
            BatteryLevelPercent = snapshot.BatteryLevelPercent is { } lvl && double.IsFinite(lvl)
                ? Math.Clamp(Math.Round(lvl, 0), 0, 100)
                : null,
            BatteryRemainingEnergyWh = snapshot.BatteryRemainingEnergyWh is { } rem && double.IsFinite(rem)
                ? Math.Round(rem, 1)
                : null,
            BatteryFullChargedEnergyWh = snapshot.BatteryFullChargedEnergyWh is { } full && double.IsFinite(full)
                ? Math.Round(full, 1)
                : null,
            BatteryDegradationPercent = snapshot.BatteryDegradationPercent is { } deg && double.IsFinite(deg)
                ? Math.Clamp(Math.Round(deg, 1), 0, 100)
                : null,
            PdLimitWatts = cfg.PdLimitWatts,
            IsNearPdLimit = isNearPdLimit,
            IsHybridDischarging = isHybridDischarging,
            SustainedHybridDischargeDuration = sustainedDuration,
            IsDischargeAlertActive = isDischargeAlertActive,
            EstimatedTimeToEmpty = estimatedTimeToEmpty,
            IsCpuSensorAvailable = snapshot.IsCpuSensorAvailable,
            IsGpuSensorAvailable = snapshot.IsGpuSensorAvailable,
            IsUsingBatteryMeasurementForSystem = usingBatteryMeasurementForSystem
        };
    }

    public static string FormatTimeRemaining(TimeSpan? timeRemaining, string language = "uk")
    {
        if (timeRemaining is null || timeRemaining.Value <= TimeSpan.Zero)
        {
            return "—";
        }

        var isEn = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase);
        var ts = timeRemaining.Value;
        var totalMinutes = (int)Math.Round(ts.TotalMinutes);
        if (totalMinutes < 1)
        {
            return isEn ? "< 1m" : "< 1 хв";
        }

        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;

        if (isEn)
        {
            if (hours == 0)
            {
                return $"~{minutes}m";
            }

            return minutes == 0 ? $"~{hours}h" : $"~{hours}h {minutes:D2}m";
        }

        if (hours == 0)
        {
            return $"~{minutes} хв";
        }

        return minutes == 0
            ? $"~{hours} год"
            : $"~{hours} год {minutes:D2} хв";
    }

    private (double CpuW, double GpuW) ApplyComponentSmoothing(
        DateTimeOffset timestamp,
        double cpuW,
        double gpuW,
        double smoothingWindowSeconds)
    {
        if (smoothingWindowSeconds <= 0.1)
        {
            _componentWindow.Clear();
            return (cpuW, gpuW);
        }

        if (_componentWindow.Count > 0 && timestamp < _componentWindow.Peek().Timestamp)
        {
            _componentWindow.Clear();
        }

        _componentWindow.Enqueue(new PowerSample(timestamp, cpuW, gpuW));

        var cutoff = timestamp - TimeSpan.FromSeconds(smoothingWindowSeconds);
        while (_componentWindow.Count > 1 && _componentWindow.Peek().Timestamp < cutoff)
        {
            _componentWindow.Dequeue();
        }

        while (_componentWindow.Count > 24)
        {
            _componentWindow.Dequeue();
        }

        double cpuSum = 0.0;
        double gpuSum = 0.0;
        foreach (var sample in _componentWindow)
        {
            cpuSum += sample.CpuW;
            gpuSum += sample.GpuW;
        }

        var count = _componentWindow.Count;
        return (cpuSum / count, gpuSum / count);
    }

    private static double ComputeAverage(Queue<double> queue)
    {
        if (queue.Count == 0)
        {
            return 0.0;
        }

        double sum = 0.0;
        foreach (var v in queue)
        {
            sum += v;
        }

        return sum / queue.Count;
    }

    private static BatteryFlowState ClassifyBatteryFlow(double netWatts, double deadband)
    {
        if (netWatts > deadband)
        {
            return BatteryFlowState.Charging;
        }

        if (netWatts < -deadband)
        {
            return BatteryFlowState.Discharging;
        }

        return BatteryFlowState.Balanced;
    }

    private static TimeSpan? CalculateTimeToEmpty(
        HardwareSnapshot snapshot,
        bool isAcOnline,
        double averageDischargeWatts)
    {
        if (averageDischargeWatts <= 0.5)
        {
            return null;
        }

        double? remainingWh = null;
        if (snapshot.BatteryRemainingEnergyWh is { } directWh && double.IsFinite(directWh) && directWh > 0.0)
        {
            remainingWh = directWh;
        }
        else if (snapshot.BatteryFullChargedEnergyWh is { } fullWh
                 && snapshot.BatteryLevelPercent is { } pct
                 && double.IsFinite(fullWh) && fullWh > 0.0
                 && double.IsFinite(pct) && pct >= 0.0)
        {
            remainingWh = fullWh * (Math.Clamp(pct, 0.0, 100.0) / 100.0);
        }

        if (remainingWh is > 0.0)
        {
            var hours = remainingWh.Value / averageDischargeWatts;
            if (double.IsFinite(hours) && hours > 0.0 && hours <= MaxValidRuntimeHours)
            {
                return TimeSpan.FromHours(hours);
            }
        }

        if (!isAcOnline && snapshot.WindowsEstimatedRunTimeSeconds is > 0 and <= 360_000)
        {
            return TimeSpan.FromSeconds(snapshot.WindowsEstimatedRunTimeSeconds.Value);
        }

        return null;
    }

    private static double SanitizeNonNegative(double? value)
        => value is { } v && double.IsFinite(v) && v > 0.0 ? v : 0.0;
}
