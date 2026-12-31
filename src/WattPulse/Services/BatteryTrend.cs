using WattPulse.Models;

namespace WattPulse.Services;

/// <summary>
/// Uses only energy changes within the current reported flow regime. The controller can
/// quantize energy in steps and lag a transition, so one step never establishes a trend.
/// </summary>
internal sealed class BatteryTrend
{
    private readonly record struct Reading(DateTimeOffset Time, double Wh);
    private readonly Queue<Reading> _samples = new();
    private int? _reportedSign;
    private int _trendSign;
    private Reading? _previous;
    private DateTimeOffset _lastChange;

    public void Clear()
    {
        _samples.Clear();
        _previous = null;
        _trendSign = 0;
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

        int? sign = raw.HasValue ? Math.Sign(raw.Value) : null;
        if (sign != _reportedSign)
        {
            Clear();
            _reportedSign = sign;
        }

        var evidence = Observe(snapshot.Timestamp, snapshot.BatteryRemainingEnergyWh);
        if (evidence is not { } trend || (unplugged && trend > 0))
            return (raw, corrected, false);

        if (raw is null || Math.Abs(raw.Value) <= deadband)
        {
            if (Math.Abs(trend) > deadband)
                return (trend, false, true);
        }
        else if (!unplugged && Math.Sign(trend) != Math.Sign(raw.Value))
        {
            return (-raw, true, false);
        }
        return (raw, corrected, false);
    }

    private double? Observe(DateTimeOffset now, double? remaining)
    {
        if (remaining is not (> 0 and < double.PositiveInfinity))
        {
            Clear();
            return null;
        }

        var current = new Reading(now, remaining.Value);
        if (_previous is { } previous)
        {
            var delta = current.Wh - previous.Wh;
            var change = Math.Abs(delta) < 0.0005 ? 0 : Math.Sign(delta);
            if (change != 0)
            {
                if ((_trendSign != 0 && change != _trendSign) ||
                    (_samples.Count > 0 && (now - _lastChange).TotalSeconds > 18 &&
                     (now - _samples.Peek().Time).TotalSeconds > 18))
                {
                    // Release a wrong-sign correction on the first physical reversal,
                    // even at a very slow charge rate. Never latch it across a plateau.
                    _samples.Clear();
                    _samples.Enqueue(previous);
                }
                _trendSign = change;
                _lastChange = now;
            }
        }
        _previous = current;
        _samples.Enqueue(current);
        while (_samples.Count > 64 || (now - _samples.Peek().Time).TotalSeconds > 60)
            _samples.Dequeue();

        var first = _samples.Peek();
        double seconds = (now - first.Time).TotalSeconds;
        double deltaWh = current.Wh - first.Wh;
        if (seconds < 6 || Math.Abs(deltaWh) < 0.006) return null;

        // Linear regression over actual sample times reduces the effect of capacity
        // quantization. The two endpoints alone may straddle one extra 12 mWh step.
        int steps = 0;
        double sumT = 0, sumWh = 0, sumTT = 0, sumTWh = 0;
        var last = first;
        foreach (var sample in _samples)
        {
            if (Math.Abs(sample.Wh - last.Wh) >= 0.0005) steps++;
            var time = (sample.Time - first.Time).TotalSeconds;
            var energy = sample.Wh - first.Wh;
            sumT += time;
            sumWh += energy;
            sumTT += time * time;
            sumTWh += time * energy;
            last = sample;
        }

        // If the EC has stopped updating, age out old evidence instead of extrapolating it.
        var staleAfter = Math.Clamp(2 * seconds / Math.Max(1, steps), 6, 18);
        if (steps < 2 || (now - _lastChange).TotalSeconds > staleAfter) return null;
        double variance = sumTT - sumT * sumT / _samples.Count;
        if (variance <= 0) return null;
        var watts = (sumTWh - sumT * sumWh / _samples.Count) * 3600 / variance;
        if (Math.Abs(watts) > 350 || (seconds < 12 && Math.Abs(deltaWh) < 0.020))
            return null;
        return watts;
    }
}
