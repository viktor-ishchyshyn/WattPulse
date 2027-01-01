using WattPulse.Models;

namespace WattPulse.Services;

/// <summary>
/// Tracks remaining battery energy alongside reported EC rates within the current power regime
/// to detect inverted controller signs, hidden/under-reported discharge, and missing rate telemetry
/// while trusting accurate direct readings across dynamic load changes.
/// </summary>
internal sealed class BatteryTrend
{
    private const double MinStepWh = 0.0005;
    private const double LargeSingleStepContradictionWh = 0.150;
    private const double MaxWindowSeconds = 90.0;
    private const double FlickerCycleWindowSeconds = 12.0;
    private const int MaxSamples = 128;

    private readonly record struct Reading(DateTimeOffset Time, double Wh, double? RawWatts);
    private readonly record struct TrendEstimate(
        double Watts,
        int Steps,
        double DurationSeconds,
        double DeltaWh,
        double? ReportedAvgWatts);

    private readonly List<Reading> _samples = new(64);
    private int? _reportedSign;
    private int _lastNonZeroReportedSign;
    private BatteryFlowState _lastKnownDirectionHint;
    private int _trendSign;
    private Reading? _previous;
    private DateTimeOffset _lastChange;
    private double _lastStepIntervalSeconds;

    // Prevents borrowing pre-stop discharge on a genuine load -> 0 W idle transition,
    // while allowing rapid flickering 0 / -X W controllers to prove ongoing discharge.
    private int _zeroGateSign;
    private double _zeroGateWh;
    private DateTimeOffset _zeroGateTime;
    private int _flickerConfirmedSign;
    private bool _underReportActive;

    public void Clear()
    {
        _samples.Clear();
        _previous = null;
        _reportedSign = null;
        _lastNonZeroReportedSign = 0;
        _lastKnownDirectionHint = BatteryFlowState.Unknown;
        _trendSign = 0;
        _lastChange = default;
        _lastStepIntervalSeconds = 0;
        _zeroGateSign = 0;
        _zeroGateWh = 0;
        _zeroGateTime = default;
        _flickerConfirmedSign = 0;
        _underReportActive = false;
    }

    public (double? Watts, bool Corrected, bool Inferred) Resolve(
        HardwareSnapshot snapshot, double? raw, double deadband)
    {
        var unplugged = snapshot.IsAcOnline == false;
        var corrected = unplugged && raw > 0;
        if (corrected) raw = -raw;

        var hint = snapshot.BatteryDirectionHint;
        if (raw == 0 && hint is BatteryFlowState.Charging or BatteryFlowState.Discharging)
        {
            // A direction without a usable magnitude must not be labelled as balanced.
            raw = null;
        }

        // Clear immediately when controller direction flags genuinely reverse (Discharging <-> Charging),
        // without wiping energy history when the same flag merely drops to Unknown for a tick.
        if (hint is BatteryFlowState.Charging or BatteryFlowState.Discharging)
        {
            bool reversedFromOppositeHint =
                (_lastKnownDirectionHint == BatteryFlowState.Discharging && hint == BatteryFlowState.Charging) ||
                (_lastKnownDirectionHint == BatteryFlowState.Charging && hint == BatteryFlowState.Discharging);
            bool firstHintOpposesTrend =
                _lastKnownDirectionHint == BatteryFlowState.Unknown &&
                ((hint == BatteryFlowState.Charging && _trendSign < 0) ||
                 (hint == BatteryFlowState.Discharging && _trendSign > 0));

            if (reversedFromOppositeHint || firstHintOpposesTrend)
            {
                Clear();
            }

            _lastKnownDirectionHint = hint;
        }

        // Quantize reported sign using deadband so +/-0.1 W noise around 0 W stays in regime 0.
        int? sign = raw is null
            ? null
            : Math.Abs(raw.Value) <= deadband
                ? 0
                : Math.Sign(raw.Value);

        if (sign != _reportedSign)
        {
            // Compare against the last non-zero sign so an intermediate 0 W sample
            // (-10 W -> 0 W -> +6 W) still resets stale opposite-direction history.
            bool oppositeNonZero = sign is -1 or 1 &&
                                   _lastNonZeroReportedSign != 0 &&
                                   sign.Value != _lastNonZeroReportedSign;

            if (oppositeNonZero)
            {
                Clear();
                if (hint is BatteryFlowState.Charging or BatteryFlowState.Discharging)
                {
                    _lastKnownDirectionHint = hint;
                }
            }
            else if (sign == 0 &&
                     (_reportedSign is -1 or 1 || (_reportedSign is null && _lastNonZeroReportedSign != 0)))
            {
                var prevActiveSign = _reportedSign is -1 or 1 ? _reportedSign.Value : _lastNonZeroReportedSign;
                if (_flickerConfirmedSign != prevActiveSign &&
                    snapshot.BatteryRemainingEnergyWh is { } rem && double.IsFinite(rem) && rem > 0)
                {
                    // Gate against borrowing pre-stop energy drops; confirm rapid flicker only
                    // when active -> 0 repeats quickly with further Wh movement (later verified
                    // against window-integrated ReportedAvgWatts so genuine -10 / 0 W bursts never trigger).
                    bool rapidFlickerRepeat =
                        _reportedSign is -1 or 1 &&
                        _zeroGateSign == prevActiveSign &&
                        _zeroGateTime != default &&
                        (snapshot.Timestamp - _zeroGateTime).TotalSeconds <= FlickerCycleWindowSeconds &&
                        Math.Abs(rem - _zeroGateWh) >= MinStepWh &&
                        Math.Sign(rem - _zeroGateWh) == prevActiveSign;

                    if (rapidFlickerRepeat)
                    {
                        _flickerConfirmedSign = prevActiveSign;
                        _zeroGateSign = 0;
                    }
                    else
                    {
                        _zeroGateSign = prevActiveSign;
                        _zeroGateWh = rem;
                        _zeroGateTime = snapshot.Timestamp;
                    }
                }
            }
            else if (sign is -1 or 1 && _zeroGateSign != 0 && _zeroGateSign != sign)
            {
                _zeroGateSign = 0;
            }

            _reportedSign = sign;
        }

        if (sign is -1 or 1)
        {
            _lastNonZeroReportedSign = sign.Value;
        }

        // Open the zero-gate only if physical energy keeps moving AFTER entering 0 W.
        if (sign == 0 && _zeroGateSign != 0 && snapshot.BatteryRemainingEnergyWh is { } curWh && double.IsFinite(curWh))
        {
            var deltaFromGate = curWh - _zeroGateWh;
            if (Math.Abs(deltaFromGate) >= MinStepWh && Math.Sign(deltaFromGate) == _zeroGateSign)
            {
                _zeroGateSign = 0;
            }
        }

        var estimate = Observe(snapshot.Timestamp, snapshot.BatteryRemainingEnergyWh, raw);
        if (estimate is not { } est || (unplugged && est.Watts > 0))
            return (raw, corrected, false);

        var trend = est.Watts;
        bool multiStepEvidence = est.Steps >= 2;
        bool strongPhysicalEvidence = est.DurationSeconds >= 18 &&
                                      est.Steps >= 3 &&
                                      Math.Abs(est.DeltaWh) >= 0.020;

        if (raw is null || Math.Abs(raw.Value) <= deadband)
        {
            if (!multiStepEvidence)
                return (raw, corrected, false);

            if (raw is null)
            {
                bool contradictsHint = (hint == BatteryFlowState.Charging && trend < 0) ||
                                       (hint == BatteryFlowState.Discharging && trend > 0);
                // Allow strong sustained physical evidence to survive occasional null ticks
                // when the EC direction flag itself is stuck inverted, while still respecting
                // freshly switched hints where no sustained opposite trend exists.
                if (contradictsHint && !strongPhysicalEvidence)
                {
                    return (raw, corrected, false);
                }

                if (Math.Abs(trend) > deadband)
                    return (trend, contradictsHint, true);

                return (raw, corrected, false);
            }

            // Reported value is inside deadband (~0 W). Infer physical trend only when actual Wh
            // movement exceeds what the EC already accounted for across the window — never on
            // genuine -10 / 0 W duty cycles where ReportedAvgWatts already matches physical ΔWh.
            if (Math.Abs(trend) > deadband && Math.Sign(trend) != _zeroGateSign)
            {
                bool flickerUnderAccounted =
                    _flickerConfirmedSign == Math.Sign(trend) &&
                    (est.ReportedAvgWatts is null || IsFlickerUnderAccounted(trend, est.ReportedAvgWatts.Value));
                bool windowWasSilentOrUnderReported =
                    est.ReportedAvgWatts is null ||
                    Math.Abs(est.ReportedAvgWatts.Value) <= deadband ||
                    IsSeverelyUnderReported(trend, est.ReportedAvgWatts.Value, _underReportActive);

                if (flickerUnderAccounted || windowWasSilentOrUnderReported)
                    return (trend, false, true);
            }

            return (raw, corrected, false);
        }

        // Override a non-zero direct reading only when the window-integrated reported rate itself
        // persistently contradicts physical ΔWh (with hysteresis to avoid boundary chatter).
        bool underReported = strongPhysicalEvidence &&
                             est.ReportedAvgWatts is { } repAvg &&
                             IsSeverelyUnderReported(trend, repAvg, _underReportActive) &&
                             IsSeverelyUnderReported(trend, raw.Value, _underReportActive);
        _underReportActive = underReported;

        if (!unplugged && Math.Sign(trend) != Math.Sign(raw.Value))
        {
            // Allow either multi-step trend or a single huge coarse step (>= 150 mWh, e.g. ~1% drop)
            // directly contradicting an active >= 5 W claim to flip the EC sign promptly.
            if (!multiStepEvidence && (Math.Abs(est.DeltaWh) < LargeSingleStepContradictionWh || Math.Abs(raw.Value) < 5.0))
                return (raw, corrected, false);

            return underReported
                ? (trend, true, true)
                : (-raw, true, false);
        }

        if (Math.Sign(trend) == Math.Sign(raw.Value) && underReported)
        {
            return (trend, false, true);
        }

        return (raw, corrected, false);
    }

    private static bool IsFlickerUnderAccounted(double trendWatts, double reportedAvgWatts) =>
        Math.Abs(trendWatts) >= Math.Max(Math.Abs(reportedAvgWatts) * 1.6, Math.Abs(reportedAvgWatts) + 1.5);

    private static bool IsSeverelyUnderReported(double trendWatts, double reportedWatts, bool alreadyActive)
    {
        double absTrend = Math.Abs(trendWatts);
        double absRep = Math.Abs(reportedWatts);
        return alreadyActive
            ? absTrend >= Math.Max(absRep * 1.45, absRep + 1.2)
            : absTrend >= Math.Max(absRep * 1.9, absRep + 1.8);
    }

    private TrendEstimate? Observe(DateTimeOffset now, double? remaining, double? rawWatts)
    {
        if (remaining is not (> 0 and < double.PositiveInfinity))
        {
            Clear();
            return null;
        }

        var current = new Reading(now, remaining.Value, rawWatts is { } r && double.IsFinite(r) ? r : null);
        if (_previous is { } previous)
        {
            var delta = current.Wh - previous.Wh;
            var change = Math.Abs(delta) < MinStepWh ? 0 : Math.Sign(delta);
            if (change != 0)
            {
                var sinceLastChange = _lastChange == default ? 0 : (now - _lastChange).TotalSeconds;
                var maxGap = _lastStepIntervalSeconds > 0
                    ? Math.Clamp(2.5 * _lastStepIntervalSeconds, 18.0, 48.0)
                    : 45.0;

                if ((_trendSign != 0 && change != _trendSign) ||
                    (_samples.Count > 0 && _lastChange != default &&
                     sinceLastChange > maxGap &&
                     (now - _samples[0].Time).TotalSeconds > maxGap))
                {
                    // Release a wrong-sign correction on the first physical reversal,
                    // even at a very slow charge rate. Never latch across a long plateau.
                    _samples.Clear();
                    _samples.Add(previous);
                    _lastStepIntervalSeconds = 0;
                    _flickerConfirmedSign = 0;
                    _underReportActive = false;
                }
                else if (_lastChange != default && sinceLastChange > 0)
                {
                    _lastStepIntervalSeconds = _lastStepIntervalSeconds <= 0
                        ? sinceLastChange
                        : (_lastStepIntervalSeconds * 0.6 + sinceLastChange * 0.4);
                }

                _trendSign = change;
                _lastChange = now;
            }
        }

        _previous = current;
        _samples.Add(current);
        TrimOlderThan(now, MaxWindowSeconds);

        // Detect a significant rate step change (load drop or load spike) and trim stale
        // pre-transition history so inferred alerts clear quickly instead of lingering for 50+ seconds.
        TrimOnRateRegimeChange(now);

        return FitWindow(now);
    }

    private void TrimOlderThan(DateTimeOffset now, double maxSeconds)
    {
        int removeCount = 0;
        while (_samples.Count - removeCount > MaxSamples ||
               (_samples.Count - removeCount > 2 && (now - _samples[removeCount].Time).TotalSeconds > maxSeconds))
        {
            removeCount++;
        }

        if (removeCount > 0)
        {
            _samples.RemoveRange(0, removeCount);
        }
    }

    private void TrimOnRateRegimeChange(DateTimeOffset now)
    {
        if (_samples.Count < 8) return;
        double totalSpan = (now - _samples[0].Time).TotalSeconds;
        if (totalSpan < 16) return;

        // Find the oldest sample inside a recent ~12 s tail (with at least 6 s of older history before it).
        int split = -1;
        for (int i = 2; i < _samples.Count - 2; i++)
        {
            double tailSeconds = (now - _samples[i].Time).TotalSeconds;
            double headSeconds = (_samples[i].Time - _samples[0].Time).TotalSeconds;
            if (tailSeconds <= 14.0 && tailSeconds >= 8.0 && headSeconds >= 6.0)
            {
                split = i;
                break;
            }
        }

        if (split < 2) return;

        double headDuration = (_samples[split].Time - _samples[0].Time).TotalSeconds;
        double tailDuration = (now - _samples[split].Time).TotalSeconds;
        double headDelta = _samples[split].Wh - _samples[0].Wh;
        double tailDelta = _samples[^1].Wh - _samples[split].Wh;
        double headRate = headDelta * 3600.0 / headDuration;
        double tailRate = tailDelta * 3600.0 / tailDuration;

        // Estimate the sensor's quantization quantum from minimum non-zero step size.
        double minStep = double.PositiveInfinity;
        for (int i = 1; i < _samples.Count; i++)
        {
            double d = Math.Abs(_samples[i].Wh - _samples[i - 1].Wh);
            if (d >= MinStepWh && d < minStep) minStep = d;
        }
        double quantum = double.IsFinite(minStep) ? minStep : 0.001;

        double expectedTailDelta = headRate * tailDuration / 3600.0;
        double mismatchWh = Math.Abs(tailDelta - expectedTailDelta);
        double mismatchThresholdWh = Math.Max(0.015, 2.0 * quantum);

        // Trim only when the recent tail diverges from the prior slope far beyond quantization noise.
        if (mismatchWh > mismatchThresholdWh &&
            Math.Abs(tailRate - headRate) > Math.Max(3.0, Math.Abs(headRate) * 0.40))
        {
            _samples.RemoveRange(0, split);
        }
    }

    private TrendEstimate? FitWindow(DateTimeOffset now)
    {
        if (_samples.Count < 2) return null;

        // Prefer a compact window (up to 60 s) when sufficient steps exist; extend up to 90 s
        // automatically for slow coarse-quantized batteries (e.g. 24 mWh steps at 4 W).
        int start = 0;
        if ((now - _samples[0].Time).TotalSeconds > 60.0)
        {
            int idx60 = 0;
            while (idx60 < _samples.Count - 2 && (now - _samples[idx60].Time).TotalSeconds > 60.0)
                idx60++;
            if (CountSteps(idx60) >= 3)
                start = idx60;
        }

        var first = _samples[start];
        var current = _samples[^1];
        double seconds = (now - first.Time).TotalSeconds;
        double deltaWh = current.Wh - first.Wh;
        if (seconds < 6 || Math.Abs(deltaWh) < 0.006) return null;

        int count = _samples.Count - start;
        int steps = 0;
        double sumT = 0, sumWh = 0, sumTT = 0, sumTWh = 0;
        double reportedEnergyWh = 0, reportedDuration = 0;
        var last = first;
        for (int i = start; i < _samples.Count; i++)
        {
            var sample = _samples[i];
            if (i > start)
            {
                if (Math.Abs(sample.Wh - last.Wh) >= MinStepWh) steps++;
                double dt = (sample.Time - last.Time).TotalSeconds;
                if (dt > 0)
                {
                    // Single missing sample falls back to its valid neighbor instead of dropping two intervals.
                    double? intervalRate = (last.RawWatts, sample.RawWatts) switch
                    {
                        ({ } ra, { } rb) => 0.5 * (ra + rb),
                        ({ } ra, null) => ra,
                        (null, { } rb) => rb,
                        _ => null
                    };
                    if (intervalRate is { } rate)
                    {
                        reportedEnergyWh += rate * dt / 3600.0;
                        reportedDuration += dt;
                    }
                }
            }

            var time = (sample.Time - first.Time).TotalSeconds;
            var energy = sample.Wh - first.Wh;
            sumT += time;
            sumWh += energy;
            sumTT += time * time;
            sumTWh += time * energy;
            last = sample;
        }

        // Age out stale evidence proportional to observed step cadence (6 s for fast ECs, up to 45 s for coarse 24 mWh ECs).
        // Also allow a single large coarse step (>= 150 mWh, e.g. ~1% EC update) within 30 s to flag a sign contradiction.
        var staleAfter = Math.Clamp(2.2 * seconds / Math.Max(1, steps), 6.0, 45.0);
        bool singleLargeCoarseStep = steps == 1 &&
                                     Math.Abs(deltaWh) >= LargeSingleStepContradictionWh &&
                                     _lastChange != default &&
                                     (now - _lastChange).TotalSeconds <= 30.0;

        if (!singleLargeCoarseStep &&
            (steps < 2 || _lastChange == default || (now - _lastChange).TotalSeconds > staleAfter))
        {
            if (_lastChange != default && (now - _lastChange).TotalSeconds > staleAfter)
            {
                _flickerConfirmedSign = 0;
                _underReportActive = false;
            }
            return null;
        }

        double variance = sumTT - sumT * sumT / count;
        if (variance <= 0) return null;
        var watts = (sumTWh - sumT * sumWh / count) * 3600.0 / variance;
        if ((!singleLargeCoarseStep && Math.Abs(watts) > 350) || (seconds < 12 && Math.Abs(deltaWh) < 0.020))
            return null;

        double? reportedAvgWatts = reportedDuration >= seconds * 0.70
            ? reportedEnergyWh * 3600.0 / reportedDuration
            : null;
        return new TrendEstimate(watts, steps, seconds, deltaWh, reportedAvgWatts);
    }

    private int CountSteps(int start)
    {
        int steps = 0;
        var last = _samples[start];
        for (int i = start + 1; i < _samples.Count; i++)
        {
            if (Math.Abs(_samples[i].Wh - last.Wh) >= MinStepWh) steps++;
            last = _samples[i];
        }
        return steps;
    }
}
