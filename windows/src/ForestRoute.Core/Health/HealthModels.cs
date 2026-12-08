namespace ForestRoute.Core.Health;

public sealed record MemorySnapshot(ulong UsedBytes, ulong TotalBytes);
public sealed record TransferSnapshot(double? IncomingBytesPerSecond, double? OutgoingBytesPerSecond);
public sealed record MetricsSnapshot(DateTimeOffset CapturedAt, double? CpuPercent, MemorySnapshot? Memory,
    TransferSnapshot Disk, TransferSnapshot Network, IReadOnlyList<DriveSnapshot> Drives);

public sealed record DriveSnapshot(string Name, string Kind, long? TotalBytes, long? FreeBytes)
{
    public bool HasCapacity => TotalBytes is > 0 && FreeBytes >= 0 && FreeBytes <= TotalBytes;
    public long? UsedBytes => HasCapacity ? TotalBytes - FreeBytes : null;
    public double? UsedPercent => HasCapacity ? UsedBytes!.Value * 100d / TotalBytes!.Value : null;
    public double FillPercent => UsedPercent ?? 0;
    public string UsedText => HealthText.Bytes(UsedBytes);
    public string FreeText => HasCapacity ? $"{HealthText.Bytes(FreeBytes)} free" : HealthText.Unavailable;
    public string PercentText => UsedPercent is { } used ? $"{used:0.0}% used" : HealthText.Unavailable;
}

public sealed record ProcessSnapshot(int Id, string Name, long? StartedUtcTicks, double? CpuPercent,
    long? MemoryBytes, string? User)
{
    public string CpuText => HealthText.Percent(CpuPercent);
    public string MemoryText => HealthText.Bytes(MemoryBytes);
    public string UserText => User ?? HealthText.Unavailable;
    public bool CanEnd => Id > 4 && Id != Environment.ProcessId && StartedUtcTicks.HasValue;
}

public enum ProcessSort { Name, Pid, Cpu, Memory, User }

public static class ProcessQuery
{
    public static IReadOnlyList<ProcessSnapshot> Apply(IEnumerable<ProcessSnapshot> source, string filter,
        string? user, ProcessSort sort, bool descending)
    {
        var rows = source.Where(p => p.Name.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase) &&
            (user is null || string.Equals(p.UserText, user, StringComparison.OrdinalIgnoreCase)));
        // Missing counters always sort last, in both directions.
        IOrderedEnumerable<ProcessSnapshot> sorted = sort switch
        {
            ProcessSort.Cpu => OrderNullable(rows, p => p.CpuPercent, descending),
            ProcessSort.Memory => OrderNullable(rows, p => p.MemoryBytes, descending),
            ProcessSort.Pid => descending ? rows.OrderByDescending(p => p.Id) : rows.OrderBy(p => p.Id),
            ProcessSort.User => descending ? rows.OrderByDescending(p => p.UserText, StringComparer.OrdinalIgnoreCase) : rows.OrderBy(p => p.UserText, StringComparer.OrdinalIgnoreCase),
            _ => descending ? rows.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase) : rows.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
        };
        return sorted.ThenBy(p => p.Id).ToArray();
    }

    private static IOrderedEnumerable<ProcessSnapshot> OrderNullable<T>(IEnumerable<ProcessSnapshot> rows,
        Func<ProcessSnapshot, T?> key, bool descending) where T : struct, IComparable<T>
    {
        var present = rows.OrderBy(p => !key(p).HasValue);
        return descending ? present.ThenByDescending(key) : present.ThenBy(key);
    }
}

public sealed record StorageHealthSnapshot(string Name, string? WindowsHealth, int? TemperatureCelsius)
{
    public string HealthText => WindowsHealth ?? Health.HealthText.Unavailable;
    public string TemperatureText => TemperatureCelsius is { } t ? $"{t} °C" : Health.HealthText.Unavailable;
    public static StorageHealthSnapshot Unavailable { get; } = new("Physical drives", null, null);

    public static StorageHealthSnapshot FromCounters(string name, ushort? health, int? temperature) => new(name,
        health switch { 0 => "Healthy (Windows)", 1 => "Warning (Windows)", 2 => "Unhealthy (Windows)", _ => null },
        // Providers commonly return zero for an unsupported sensor. Do not present it as a measurement.
        temperature is > 0 and < 255 ? temperature : null);
}

public static class HealthText
{
    public const string Unavailable = "Not available";
    public static string Percent(double? value) => value is { } n ? $"{n:0.0}%" : Unavailable;
    public static string Bytes(long? value) => value is { } bytes ? Bytes((double)bytes) : Unavailable;
    public static string Bytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int unit = 0;
        while (bytes >= 1000 && unit < units.Length - 1) { bytes /= 1000; unit++; }
        return $"{bytes:0.##} {units[unit]}";
    }
    public static string Rate(double? value) => value is { } n ? Bytes(n) + "/s" : Unavailable;
}

public sealed class MetricHistory(int capacity = 40)
{
    private readonly Queue<double?> _values = new();
    public IReadOnlyList<double?> Values => _values.ToArray();
    public void Add(double? value)
    {
        _values.Enqueue(value is { } n && double.IsFinite(n) && n >= 0 ? n : null);
        while (_values.Count > Math.Max(2, capacity)) _values.Dequeue();
    }
    public void Clear() => _values.Clear();
}
