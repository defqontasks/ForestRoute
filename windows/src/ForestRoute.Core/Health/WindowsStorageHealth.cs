using System.Management;
using System.Runtime.Versioning;

namespace ForestRoute.Core.Health;

public static class StorageHealthReader
{
    public static IReadOnlyList<StorageHealthSnapshot> Read(Func<IReadOnlyList<StorageHealthSnapshot>> query)
    {
        try
        {
            var disks = query();
            return disks.Count == 0 ? [StorageHealthSnapshot.Unavailable] : disks;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return [StorageHealthSnapshot.Unavailable]; }
    }
}

[SupportedOSPlatform("windows")]
public static class WindowsStorageHealth
{
    // Local WMI only; these slower provider queries run separately from live activity sampling.
    public static IReadOnlyList<StorageHealthSnapshot> Capture() => StorageHealthReader.Read(() => Query());

    internal static IReadOnlyList<StorageHealthSnapshot> Query(Action<Exception>? onCounterError = null)
    {
        var options = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), ReturnImmediately = true, Rewindable = false };
        using var search = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\Microsoft\Windows\Storage"),
            new ObjectQuery("SELECT * FROM MSFT_PhysicalDisk"), options);
        using var disks = search.Get();
        var result = new List<StorageHealthSnapshot>();
        foreach (ManagementObject disk in disks)
        {
            using (disk)
            {
                string name = disk["FriendlyName"] as string ?? "Physical drive";
                if (disk["DeviceId"] is string id) name += $" · Disk {id}";
                ushort? health = disk["HealthStatus"] is { } status ? Convert.ToUInt16(status) : null;
                int? temperature = null;
                try
                {
                    // Use the documented association, not an assumed physical-disk/volume ID match.
                    using var counters = disk.GetRelated("MSFT_StorageReliabilityCounter", "MSFT_PhysicalDiskToStorageReliabilityCounter",
                        null, null, null, null, false, options);
                    foreach (ManagementObject counter in counters)
                    {
                        using (counter)
                        {
                            if (counter["Temperature"] is { } value) temperature = Convert.ToInt32(value);
                        }
                        break;
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { onCounterError?.Invoke(ex); }
                result.Add(StorageHealthSnapshot.FromCounters(name, health, temperature));
            }
        }
        return result;
    }
}
