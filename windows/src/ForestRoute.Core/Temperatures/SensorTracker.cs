namespace ForestRoute.Core.Temperatures;

/// <summary>Session-owned min/max and a bounded three-minute history. Never carries a stale current value.</summary>
public sealed class SensorTracker(int historyCapacity = 90)
{
    private sealed class Entry(SensorReading reading, double value)
    {
        public SensorReading Reading = reading;
        public double? Current;
        public double Min = value, Max = value;
        public readonly Queue<SensorPoint> History = new();
    }
    private readonly int _capacity = historyCapacity > 0 ? historyCapacity : throw new ArgumentOutOfRangeException(nameof(historyCapacity));
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    public static readonly TimeSpan HistoryWindow = TimeSpan.FromMinutes(3);

    public IReadOnlyList<TrackedSensor> Sample(IEnumerable<SensorReading> readings, DateTimeOffset time)
    {
        foreach (var entry in _entries.Values) entry.Current = null;
        foreach (var reading in readings.Where(SensorValidation.IsValid).DistinctBy(r => r.Id, StringComparer.OrdinalIgnoreCase))
        {
            double value = reading.Value!.Value;
            if (!_entries.TryGetValue(reading.Id, out var entry)) _entries[reading.Id] = entry = new(reading, value);
            entry.Reading = reading; entry.Current = value;
            entry.Min = Math.Min(entry.Min, value); entry.Max = Math.Max(entry.Max, value);
        }
        foreach (var entry in _entries.Values)
        {
            entry.History.Enqueue(new(time, entry.Current));
            while (entry.History.Count > _capacity || (entry.History.TryPeek(out var first) && time - first.Time > HistoryWindow))
                entry.History.Dequeue();
        }
        return _entries.Values.Select(e => new TrackedSensor(e.Reading, e.Current, e.Min, e.Max, e.History.ToArray())).ToArray();
    }
}

public static class TemperatureMerger
{
    public static IReadOnlyList<SensorReading> Merge(IEnumerable<SourceSnapshot> snapshots)
    {
        // A fallback is chosen per hardware kind AND sensor kind. A board fan must not
        // suppress ACPI temperatures. Never infer that two equally named drives are one drive.
        var occupied = new HashSet<(HardwareKind, SensorKind)>();
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<SensorReading>();
        foreach (var source in snapshots.OrderBy(s => s.Name == LibreHardwareMonitorSource.SourceName ? 0 : 1))
        {
            var accepted = source.Sensors.Where(SensorValidation.IsValid).Where(r => !occupied.Contains((r.HardwareKind, r.SensorKind))).ToArray();
            foreach (var reading in accepted)
                if (identities.Add(reading.Id)) result.Add(reading);
            foreach (var reading in accepted) occupied.Add((reading.HardwareKind, reading.SensorKind));
        }
        return result;
    }
}
