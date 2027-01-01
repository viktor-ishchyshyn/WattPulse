using WattPulse.Models;

namespace WattPulse.Services;

/// <summary>One calculator per polling stream. All state is bounded and scoped to a continuous run.</summary>
public sealed class PowerCalculator
{
    private const double MaxValidRuntimeHours = 99;
    private readonly record struct PowerSample(DateTimeOffset At, double? Cpu, double? Gpu, double? Net);
    private readonly record struct Stream(bool? Online, string? BatterySet, double Refresh,
        double Window, double Threshold, double Delay, double Deadband);
    private readonly record struct Regime(BatteryFlowState Flow, bool AboveThreshold,
        bool Corrected, bool Inferred, bool NeedsGpu, string? CpuSource, string? GpuSource);

    private readonly Queue<PowerSample> _window = new();
    private readonly BatteryTrend _trend = new();
    private readonly OffsetCalibration _calibration = new();
    private readonly Queue<double> _discharge = new();
    private DateTimeOffset? _drainStart;
    private DateTimeOffset? _lastTimestamp;
    private Stream? _stream;
    private Regime? _regime;

    public void Reset()
    {
        _window.Clear();
        _trend.Clear();
        _calibration.Clear();
        _discharge.Clear();
        _drainStart = _lastTimestamp = null;
        _stream = null;
        _regime = null;
    }

    public PowerStatus Compute(HardwareSnapshot snapshot, AppConfig config)
    {
        var cfg = config.Normalize();
        var now = snapshot.Timestamp;
        var ac = snapshot.IsAcOnline;
        var stream = new Stream(ac, snapshot.BatterySetId, cfg.RefreshIntervalSeconds,
            cfg.SmoothingWindowSeconds, cfg.DischargeAlertThresholdWatts,
            cfg.DischargeAlertDelaySeconds, cfg.BatteryBalanceDeadbandWatts);

        if (_stream != stream || (_lastTimestamp is { } prevTime && now <= prevTime))
        {
            Reset();
        }
        else if (_lastTimestamp is { } last)
        {
            var gapSeconds = (now - last).TotalSeconds;
            var fullResetGap = Math.Max(45.0, 10.0 * stream.Refresh);
            var smoothResetGap = 2.5 * stream.Refresh;

            if (gapSeconds > fullResetGap)
            {
                // Long gap (e.g. sleep/hibernate without WM_POWERBROADCAST): discard all history.
                Reset();
            }
            else if (gapSeconds > smoothResetGap)
            {
                // Moderate polling stall under 100% CPU/GPU stress: drop stale smoothing/calibration
                // samples, but preserve BatteryTrend (which uses real timestamps) so inverted-sign
                // detection survives 5-25 s sensor contention.
                _window.Clear();
                _calibration.Clear();
                if (gapSeconds > 30.0)
                {
                    _drainStart = null;
                    _discharge.Clear();
                }
            }
        }
        _stream = stream;
        _lastTimestamp = now;

        var (net, corrected, inferred) = _trend.Resolve(snapshot, ReadNetRate(snapshot), stream.Deadband);
        var state = ClassifyBatteryFlow(net, stream.Deadband);
        if (state == BatteryFlowState.Unknown)
        {
            state = snapshot.BatteryDirectionHint;
            if (ac == false && state == BatteryFlowState.Charging) state = BatteryFlowState.Unknown;
        }
        if (state == BatteryFlowState.Balanced) net = 0;

        var draining = ac == true && net < -stream.Threshold;
        _drainStart = draining ? _drainStart ?? now : null;
        var duration = now - (_drainStart ?? now);
        var regime = new Regime(state, draining, corrected, inferred, snapshot.RequiresGpuPower,
            snapshot.CpuSensorSource, snapshot.GpuSensorSource);
        if (regime != _regime)
        {
            _window.Clear();
            _calibration.Clear();
            if (_regime?.Flow != state || _regime?.Inferred != inferred || _regime?.Corrected != corrected)
                _discharge.Clear();
        }
        _regime = regime;

        var cpu = snapshot.IsCpuSensorAvailable ? snapshot.CpuPowerWatts : null;
        var gpu = snapshot.IsGpuSensorAvailable ? snapshot.GpuPowerWatts : null;
        var components = cpu + (snapshot.RequiresGpuPower ? gpu : 0);
        var measured = ac == false && net < 0;
        var offset = _calibration.Observe(now, components, measured && !inferred && !corrected ? -net : null);

        // Average the same complete tuples for all AC terms. Never mix a current
        // battery rate with historical package powers, or insert synthetic zeroes.
        var sample = new PowerSample(now, cpu, gpu, net);
        if (components is null || net is null || stream.Window <= 0 || ac != true)
            _window.Clear();
        else
            sample = Smooth(sample, stream.Window);

        var estimated = sample.Cpu + (snapshot.RequiresGpuPower ? sample.Gpu : 0) + cfg.BaseSystemOffset;
        var system = measured ? -net : estimated;
        double? input = ac switch
        {
            false => 0,
            true => system + sample.Net,
            null => null
        };
        // Small negative residuals (-5..0 W) can happen from BaseSystemOffset tolerance; clamp to 0.
        // Larger negative values indicate genuinely inconsistent telemetry.
        if (input < -5) input = null;
        else if (input < 0) input = 0;

        if (net < 0)
        {
            _discharge.Enqueue(-net.Value);
            if (_discharge.Count > 8) _discharge.Dequeue();
        }
        else _discharge.Clear();

        var eta = net < 0 || (ac == false && net is null)
            ? CalculateTimeToEmpty(snapshot, ac, _discharge.Count > 0 ? _discharge.Average() : 0)
            : null;

        return new PowerStatus
        {
            Timestamp = now,
            IsAcOnline = ac,
            PdInputWatts = Rounded(input),
            SystemPowerWatts = Rounded(system),
            NetBatteryWatts = Rounded(sample.Net),
            BatteryState = state,
            CpuPowerWatts = Rounded(sample.Cpu),
            GpuPowerWatts = Rounded(sample.Gpu),
            RequiresGpuPower = snapshot.RequiresGpuPower,
            ConfiguredOffsetWatts = cfg.BaseSystemOffset,
            ImpliedOffsetOnBatteryWatts = offset,
            BatteryLevelPercent = Percent(snapshot.BatteryLevelPercent, 0),
            BatteryRemainingEnergyWh = Rounded(snapshot.BatteryRemainingEnergyWh),
            BatteryFullChargedEnergyWh = Rounded(snapshot.BatteryFullChargedEnergyWh),
            BatteryDegradationPercent = Percent(snapshot.BatteryDegradationPercent, 1),
            PdLimitWatts = cfg.PdLimitWatts,
            IsNearPdLimit = ac == true && input >= cfg.PdLimitWatts * 0.92,
            IsHybridDischarging = draining,
            SustainedHybridDischargeDuration = duration,
            IsDischargeAlertActive = draining && duration.TotalSeconds >= stream.Delay,
            EstimatedTimeToEmpty = eta,
            IsUsingBatteryMeasurementForSystem = measured && !inferred,
            IsBatterySignCorrected = corrected,
            IsBatteryRateEstimated = inferred
        };
    }

    private static double? ReadNetRate(HardwareSnapshot snapshot)
    {
        var charge = snapshot.BatteryChargeRateWatts;
        var discharge = snapshot.BatteryDischargeRateWatts;
        if (charge is null && discharge is null) return null;
        if (charge is { } c && (!double.IsFinite(c) || c < 0)) return null;
        if (discharge is { } d && (!double.IsFinite(d) || d < 0)) return null;
        return (charge ?? 0) - (discharge ?? 0);
    }

    private PowerSample Smooth(PowerSample current, double seconds)
    {
        _window.Enqueue(current);
        while (_window.Count > 32 || (current.At - _window.Peek().At).TotalSeconds > seconds)
            _window.Dequeue();

        return new PowerSample(current.At, _window.Average(s => s.Cpu),
            _window.Average(s => s.Gpu), _window.Average(s => s.Net));
    }

    private static double? Rounded(double? value) =>
        value is { } v && double.IsFinite(v) ? Math.Round(v, 1) : null;

    private static double? Percent(double? value, int digits) =>
        value is { } v && double.IsFinite(v) ? Math.Clamp(Math.Round(v, digits), 0, 100) : null;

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

    private static BatteryFlowState ClassifyBatteryFlow(double? netWatts, double deadband)
    {
        if (netWatts is null) return BatteryFlowState.Unknown;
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
        bool? isAcOnline,
        double averageDischargeWatts)
    {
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

        if (remainingWh is > 0.0 && averageDischargeWatts > 0)
        {
            var hours = remainingWh.Value / averageDischargeWatts;
            if (double.IsFinite(hours) && hours > 0.0 && hours <= MaxValidRuntimeHours)
            {
                return TimeSpan.FromHours(hours);
            }
        }

        if (isAcOnline == false && snapshot.WindowsEstimatedRunTimeSeconds is > 0 and <= 360_000)
        {
            return TimeSpan.FromSeconds(snapshot.WindowsEstimatedRunTimeSeconds.Value);
        }

        return null;
    }

}
