using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ForestRoute.Core.Temperatures;

[SupportedOSPlatform("windows")]
public sealed class WindowsThermalZoneSource : ITemperatureSource
{
    public const string SourceName = "Windows thermal zones";
    public string Name => SourceName;
    public Task<SourceSnapshot> ReadAsync()
    {
        var readings = ReadPdh();
        if (readings.Count > 0) return Task.FromResult(new SourceSnapshot(Name, readings, SensorAvailability.Available, "PDH Thermal Zone Information (Kelvin)"));
        try
        {
            using var search = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\wmi"),
                new ObjectQuery("SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"),
                new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), ReturnImmediately = true });
            using var zones = search.Get();
            foreach (ManagementObject zone in zones)
            {
                using (zone)
                {
                    string name = zone["InstanceName"] as string ?? "Unknown zone";
                    if (zone["CurrentTemperature"] is { } value)
                        Add(readings, name, SensorValidation.DeciKelvinToCelsius(Convert.ToDouble(value)));
                }
            }
            return Task.FromResult(new SourceSnapshot(Name, readings,
                readings.Count > 0 ? SensorAvailability.Available : SensorAvailability.NotPresent,
                readings.Count > 0 ? "WMI ACPI thermal zones (deci-Kelvin)" : "Windows did not expose ACPI thermal zones."));
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
        { return Task.FromResult(new SourceSnapshot(Name, [], SensorAvailability.NeedsAdministrator, "ACPI thermal zones require administrator access.")); }
        catch (UnauthorizedAccessException)
        { return Task.FromResult(new SourceSnapshot(Name, [], SensorAvailability.NeedsAdministrator, "ACPI thermal zones require administrator access.")); }
        catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.InvalidClass or ManagementStatus.NotFound or ManagementStatus.NotSupported)
        { return Task.FromResult(new SourceSnapshot(Name, [], SensorAvailability.NotPresent, "Windows did not expose ACPI thermal zones.")); }
    }

    private static void Add(List<SensorReading> readings, string name, double value)
    {
        var reading = new SensorReading("acpi:" + name, "ACPI thermal zones", HardwareKind.Board,
            "ACPI thermal zone · " + name, SensorKind.Temperature, value, "°C");
        if (SensorValidation.IsValid(reading)) readings.Add(reading);
    }

    private static List<SensorReading> ReadPdh()
    {
        var readings = new List<SensorReading>();
        if (PdhOpenQueryW(null, 0, out nint query) != 0) return readings;
        try
        {
            if (PdhAddEnglishCounterW(query, @"\Thermal Zone Information(*)\Temperature", 0, out nint counter) != 0 || PdhCollectQueryData(query) != 0) return readings;
            uint bytes = 0, count = 0;
            const uint MoreData = 0x800007D2, DoubleFormat = 0x200;
            if (PdhGetFormattedCounterArrayW(counter, DoubleFormat, ref bytes, ref count, 0) != MoreData || bytes == 0 || bytes > 1024 * 1024) return readings;
            nint buffer = Marshal.AllocHGlobal((int)bytes);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, DoubleFormat, ref bytes, ref count, buffer) != 0) return readings;
                int size = Marshal.SizeOf<CounterItem>();
                for (int i = 0; i < count && (i + 1) * size <= bytes; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(buffer + i * size);
                    if (item.Value.Status is 0 or 1)
                        Add(readings, Marshal.PtrToStringUni(item.Name) ?? "Unknown zone", SensorValidation.KelvinToCelsius(item.Value.Value));
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { PdhCloseQuery(query); }
        return readings;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct CounterValue { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Value; }
    [StructLayout(LayoutKind.Sequential)] private struct CounterItem { public nint Name; public CounterValue Value; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, nuint data, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(nint query, string path, nuint data, out nint counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bytes, ref uint count, nint buffer);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
}
