using LibreHardwareMonitor.Hardware;
using LhmHardwareKind = LibreHardwareMonitor.Hardware.HardwareType;

namespace ForestRoute.Core.Temperatures;

/// <summary>Opened lazily by TemperatureService's bounded background reader. No downloads, controls or reports.</summary>
public sealed class LibreHardwareMonitorSource : ITemperatureSource, IDisposable
{
    public const string SourceName = "LibreHardwareMonitor";
    public string Name => SourceName;
    private readonly object _sync = new();
    private Computer? _computer;
    private bool _disposed;

    public Task<SourceSnapshot> ReadAsync()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                if (_computer is null)
                {
                    _computer = new Computer
                    {
                        // LHM 0.9.6's CpuId invokes x86 machine code, even in its ARM64 DLL.
                        // Never execute that on a native ARM64 process. Other groups/fallbacks still work.
                        IsCpuEnabled = System.Runtime.Intrinsics.X86.X86Base.IsSupported,
                        IsGpuEnabled = true, IsStorageEnabled = true,
                        IsMotherboardEnabled = true, IsControllerEnabled = true,
                        IsNetworkEnabled = false, IsMemoryEnabled = false, IsBatteryEnabled = false,
                        IsPsuEnabled = false, IsPowerMonitorEnabled = false
                    };
                    _computer.Open();
                }
                var readings = new List<SensorReading>();
                foreach (var hardware in _computer.Hardware) Visit(hardware, readings);
                return Task.FromResult(new SourceSnapshot(Name, readings,
                    readings.Count > 0 ? SensorAvailability.Available : SensorAvailability.NotPresent,
                    readings.Count > 0 ? "Local hardware sensors" : "No supported hardware sensors were reported."));
            }
            catch
            {
                Close(); // The service reports the error and applies the retry delay.
                throw;
            }
        }
    }

    private static void Visit(IHardware hardware, List<SensorReading> readings)
    {
        hardware.Update();
        var kind = hardware.HardwareType switch
        {
            LhmHardwareKind.Cpu => HardwareKind.Cpu,
            LhmHardwareKind.GpuNvidia or LhmHardwareKind.GpuAmd or LhmHardwareKind.GpuIntel => HardwareKind.Gpu,
            LhmHardwareKind.Storage => HardwareKind.Storage,
            _ => HardwareKind.Board
        };
        foreach (var sensor in hardware.Sensors)
        {
            SensorKind? sensorKind = sensor.SensorType switch
            { SensorType.Temperature => SensorKind.Temperature, SensorType.Fan => SensorKind.Fan, SensorType.Voltage => SensorKind.Voltage, _ => null };
            if (sensorKind is not { } type) continue;
            var reading = new SensorReading("lhm:" + sensor.Identifier, hardware.Name, kind, sensor.Name, type, sensor.Value,
                type == SensorKind.Temperature ? "°C" : type == SensorKind.Fan ? "RPM" : "V");
            if (SensorValidation.IsValid(reading)) readings.Add(reading);
        }
        foreach (var child in hardware.SubHardware) Visit(child, readings);
    }

    private void Close()
    {
        try { _computer?.Close(); }
        finally { _computer = null; }
    }
    public void Dispose() { lock (_sync) { _disposed = true; Close(); } }
}
