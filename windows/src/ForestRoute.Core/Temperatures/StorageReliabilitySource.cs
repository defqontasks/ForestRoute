using System.Management;
using System.Runtime.Versioning;
using ForestRoute.Core.Health;

namespace ForestRoute.Core.Temperatures;

[SupportedOSPlatform("windows")]
public sealed class StorageReliabilitySource : ITemperatureSource
{
    public const string SourceName = "Windows storage reliability";
    public string Name => SourceName;
    public Task<SourceSnapshot> ReadAsync()
    {
        Exception? error = null;
        var disks = WindowsStorageHealth.Query(ex => error ??= ex);
        var readings = disks.Select(d => new SensorReading("storage:" + d.Name, d.Name, HardwareKind.Storage,
            "Drive temperature", SensorKind.Temperature, d.TemperatureCelsius, "°C")).Where(SensorValidation.IsValid).ToArray();
        var state = readings.Length > 0 ? SensorAvailability.Available : error switch
        {
            UnauthorizedAccessException => SensorAvailability.NeedsAdministrator,
            ManagementException { ErrorCode: ManagementStatus.AccessDenied } => SensorAvailability.NeedsAdministrator,
            ManagementException { ErrorCode: ManagementStatus.NotSupported or ManagementStatus.InvalidClass or ManagementStatus.NotFound } => SensorAvailability.NotPresent,
            not null => SensorAvailability.Error,
            _ => SensorAvailability.NotPresent
        };
        return Task.FromResult(new SourceSnapshot(Name, readings, state, readings.Length > 0
            ? "MSFT_StorageReliabilityCounter" : state == SensorAvailability.NeedsAdministrator
            ? "Storage reliability temperatures require administrator access."
            : error?.Message ?? "Windows did not expose drive temperatures."));
    }
}
