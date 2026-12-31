namespace WattPulse.Services;

/// <summary>Median of simultaneous raw readings after a continuous steady interval.</summary>
internal sealed class OffsetCalibration
{
    private readonly record struct Sample(DateTimeOffset At, double Components, double Draw)
    {
        public double Offset => Draw - Components;
    }

    private readonly Queue<Sample> _samples = new();

    public void Clear() => _samples.Clear();

    public double? Observe(DateTimeOffset now, double? components, double? draw)
    {
        if (components is null || draw is null || draw - components is < 0 or > 100)
        {
            Clear();
            return null;
        }

        _samples.Enqueue(new Sample(now, components.Value, draw.Value));
        while (_samples.Count > 32 || (now - _samples.Peek().At).TotalSeconds > 22)
            _samples.Dequeue();

        if (_samples.Count < 4 || (now - _samples.Peek().At).TotalSeconds < 15) return null;

        // Do not turn a load transition or a delayed EC response into a permanent offset.
        if (_samples.Max(s => s.Draw) - _samples.Min(s => s.Draw) > 5 ||
            _samples.Max(s => s.Components) - _samples.Min(s => s.Components) > 5 ||
            _samples.Max(s => s.Offset) - _samples.Min(s => s.Offset) > 3) return null;

        var sorted = _samples.Select(s => s.Offset).Order().ToArray();
        return Math.Round((sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2, 1);
    }
}
