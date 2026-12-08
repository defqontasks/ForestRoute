namespace ForestRoute.Core.Temperatures;

public enum HardwareKind { Cpu, Gpu, Storage, Board }
public enum SensorKind { Temperature, Fan, Voltage }
public enum SensorAvailability { Available, NeedsAdministrator, DriverNotInstalled, NotPresent, VirtualMachine, Error }
public enum TemperatureStatus { Normal, Warm, Hot }

public sealed record SensorReading(string Id, string Hardware, HardwareKind HardwareKind,
    string SensorName, SensorKind SensorKind, double? Value, string Unit);

public sealed record SourceSnapshot(string Name, IReadOnlyList<SensorReading> Sensors,
    SensorAvailability Availability, string Reason);

public interface ITemperatureSource
{
    string Name { get; }
    Task<SourceSnapshot> ReadAsync();
}

public sealed record TemperatureEnvironment(bool IsVirtualMachine, bool IsElevated, bool? PawnIoInstalled,
    string? DetectionIssue = null, bool CpuUsesPawnIo = true);
public sealed record SensorPoint(DateTimeOffset Time, double? Value);
public sealed record TrackedSensor(SensorReading Reading, double? Current, double Min, double Max,
    IReadOnlyList<SensorPoint> History)
{
    public TemperatureStatus? Status => Reading.SensorKind == SensorKind.Temperature && Current is { } value
        ? TemperatureStatusClassifier.Classify(Reading.HardwareKind, value) : null;
}
public sealed record TemperatureGroup(HardwareKind Kind, TrackedSensor? Hottest, SensorAvailability Availability, string Reason);
public sealed record TemperatureSnapshot(DateTimeOffset Time, IReadOnlyList<TrackedSensor> Sensors,
    IReadOnlyList<TemperatureGroup> Groups, IReadOnlyList<SourceSnapshot> Sources,
    bool NeedsAdministrator, bool NeedsPawnIo, string? Message);

public static class TemperatureStatusClassifier
{
    // Informational thresholds, not hardware safety limits or a diagnosis. CPU/GPU junction
    // and storage/board sensors have different normal ranges; use the requested per-kind bands.
    public const double CpuWarm = 70, CpuHot = 85;
    public const double GpuWarm = 75, GpuHot = 88;
    public const double StorageWarm = 50, StorageHot = 65;
    public const double BoardWarm = 60, BoardHot = 75;

    public static TemperatureStatus Classify(HardwareKind kind, double value)
    {
        var (warm, hot) = kind switch
        {
            HardwareKind.Cpu => (CpuWarm, CpuHot), HardwareKind.Gpu => (GpuWarm, GpuHot),
            HardwareKind.Storage => (StorageWarm, StorageHot), _ => (BoardWarm, BoardHot)
        };
        return value >= hot ? TemperatureStatus.Hot : value >= warm ? TemperatureStatus.Warm : TemperatureStatus.Normal;
    }
}

public static class SensorValidation
{
    public static bool IsValid(SensorReading reading) => !string.IsNullOrWhiteSpace(reading.Id) &&
        reading.Value is { } value && double.IsFinite(value) && (reading.SensorKind switch
        {
            // LHM also labels Intel's distance-to-limit (a delta, not a temperature)
            // as Temperature. Do not classify it as a current absolute Celsius reading.
            SensorKind.Temperature => value > 0 && value <= 125 &&
                !reading.SensorName.Contains("Distance to TjMax", StringComparison.OrdinalIgnoreCase),
            SensorKind.Fan => value >= 0, // A stopped fan can legitimately report zero RPM.
            SensorKind.Voltage => true, // Negative rails and zero volts are legitimate; no temperature status.
            _ => false
        });

    public static double KelvinToCelsius(double kelvin) => kelvin - 273.15;
    public static double DeciKelvinToCelsius(double deciKelvin) => deciKelvin / 10 - 273.15;
}

public static class TemperatureMessages
{
    public const string VirtualMachine = "This looks like a virtual machine; it does not expose hardware temperature sensors.";
    public const string Administrator = "Some sensors need administrator access";
    public const string PawnIo = "CPU temperature needs the optional PawnIO driver (pawnio.eu). ForestRoute does not install or bundle drivers.";
    public static string Label(HardwareKind kind) => kind switch
    { HardwareKind.Cpu => "CPU", HardwareKind.Gpu => "GPU", HardwareKind.Storage => "Storage", _ => "Board/System" };

    public static TemperatureSnapshot Create(DateTimeOffset time, IReadOnlyList<TrackedSensor> sensors,
        IReadOnlyList<SourceSnapshot> sources, TemperatureEnvironment environment)
    {
        if (environment.IsVirtualMachine) sensors = [];
        var groups = Enum.GetValues<HardwareKind>().Select(kind =>
        {
            var hottest = sensors.Where(s => s.Reading.HardwareKind == kind && s.Reading.SensorKind == SensorKind.Temperature && s.Current.HasValue)
                .OrderByDescending(s => s.Current).FirstOrDefault();
            if (hottest is not null) return new TemperatureGroup(kind, hottest, SensorAvailability.Available, "Live sensor reading");
            if (environment.IsVirtualMachine) return new(kind, null, SensorAvailability.VirtualMachine, "VM exposes no sensors.");
            if (kind == HardwareKind.Cpu && !environment.CpuUsesPawnIo)
                return new(kind, null, SensorAvailability.NotPresent, "CPU sensor provider does not support ARM64.");
            if (kind == HardwareKind.Cpu && environment.PawnIoInstalled == false)
                return new(kind, null, SensorAvailability.DriverNotInstalled, "Optional PawnIO driver is not installed.");
            var relevant = sources.Where(s => s.Name == LibreHardwareMonitorSource.SourceName ||
                (kind == HardwareKind.Board && s.Name == WindowsThermalZoneSource.SourceName) ||
                (kind == HardwareKind.Storage && s.Name == StorageReliabilitySource.SourceName)).ToArray();
            var failure = relevant.FirstOrDefault(s => s.Availability == SensorAvailability.NeedsAdministrator)
                ?? relevant.FirstOrDefault(s => s.Availability == SensorAvailability.Error);
            return new(kind, null, failure?.Availability ?? SensorAvailability.NotPresent,
                failure?.Reason ?? "No valid temperature sensor was reported.");
        }).ToArray();
        bool missing = groups.Any(g => g.Hottest is null);
        return new(time, sensors, groups, sources, !environment.IsVirtualMachine && !environment.IsElevated && missing,
            !environment.IsVirtualMachine && environment.CpuUsesPawnIo && environment.PawnIoInstalled == false && groups[0].Hottest is null,
            environment.IsVirtualMachine ? VirtualMachine : environment.DetectionIssue);
    }
}
