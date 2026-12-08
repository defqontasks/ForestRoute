using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ForestRoute.Core.Health;

/// <summary>Local counters only. Call serially from a worker; no WMI on the one-second path.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsMetricsSampler : IDisposable
{
    private nint _query, _cpu, _diskRead, _diskWrite;
    private bool _initialized;
    private Dictionary<string, (long Received, long Sent)> _network = [];
    private long _networkTimestamp;

    public MetricsSnapshot Capture()
    {
        if (!_initialized) Initialize();
        bool collected = _query != 0 && PdhCollectQueryData(_query) == 0;
        double? cpu = collected ? Read(_cpu) : null;
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        MemorySnapshot? ram = GlobalMemoryStatusEx(ref memory) && memory.TotalPhysical > 0 && memory.AvailablePhysical <= memory.TotalPhysical
            ? new(memory.TotalPhysical - memory.AvailablePhysical, memory.TotalPhysical) : null;
        return new(DateTimeOffset.UtcNow, cpu is { } n ? Math.Clamp(n, 0, 100) : null, ram,
            new(collected ? Read(_diskRead) : null, collected ? Read(_diskWrite) : null), ReadNetwork(), ReadDrives());
    }

    private void Initialize()
    {
        _initialized = true;
        if (PdhOpenQueryW(null, 0, out _query) != 0) { _query = 0; return; }
        _cpu = Add(@"\Processor Information(_Total)\% Processor Time");
        if (_cpu == 0) _cpu = Add(@"\Processor(_Total)\% Processor Time");
        _diskRead = Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        _diskWrite = Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
    }

    private nint Add(string path) => PdhAddEnglishCounterW(_query, path, 0, out nint counter) == 0 ? counter : 0;
    private static double? Read(nint counter) => counter != 0 &&
        PdhGetFormattedCounterValue(counter, 0x200, out _, out var value) == 0 &&
        value.Status is 0 or 1 && double.IsFinite(value.Value) && value.Value >= 0 ? value.Value : null;

    private TransferSnapshot ReadNetwork()
    {
        long now = Stopwatch.GetTimestamp();
        double seconds = _networkTimestamp == 0 ? 0 : Stopwatch.GetElapsedTime(_networkTimestamp, now).TotalSeconds;
        var next = new Dictionary<string, (long Received, long Sent)>();
        double received = 0, sent = 0;
        bool available = false, incomplete = false;
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                try
                {
                    var stats = adapter.GetIPStatistics();
                    next[adapter.Id] = (stats.BytesReceived, stats.BytesSent);
                    if (seconds > 0 && _network.TryGetValue(adapter.Id, out var before) && stats.BytesReceived >= before.Received && stats.BytesSent >= before.Sent)
                    {
                        received += (stats.BytesReceived - before.Received) / seconds;
                        sent += (stats.BytesSent - before.Sent) / seconds;
                        available = true;
                    }
                    else incomplete = true;
                }
                catch (NetworkInformationException) { incomplete = true; }
            }
        }
        catch (NetworkInformationException) { incomplete = true; }
        _network = next; _networkTimestamp = now;
        return available && !incomplete ? new(received, sent) : new(null, null);
    }

    private static IReadOnlyList<DriveSnapshot> ReadDrives()
    {
        var result = new List<DriveSnapshot>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                // Never touch mapped network volumes (including capacity queries).
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) continue;
                string kind = drive.DriveType == DriveType.Removable ? "Removable volume" : "Local volume";
                try
                {
                    string label = drive.VolumeLabel;
                    result.Add(new(string.IsNullOrWhiteSpace(label) ? drive.Name : $"{label} ({drive.Name})", kind, drive.TotalSize, drive.TotalFreeSpace));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
                { result.Add(new(drive.Name, kind, null, null)); }
            }
        }
        catch (IOException) { }
        return result;
    }

    public void Reset()
    {
        if (_query != 0) PdhCloseQuery(_query);
        _query = _cpu = _diskRead = _diskWrite = 0;
        _initialized = false; _network.Clear(); _networkTimestamp = 0;
    }
    public void Dispose() => Reset();

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct CounterValue { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Value; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, nuint data, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(nint query, string path, nuint data, out nint counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out CounterValue value);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
