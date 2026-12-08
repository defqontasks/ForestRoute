using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ForestRoute.Core.Battery;

/// <summary>Read-only public local Windows APIs. No network, powercfg process, or private telemetry database.</summary>
public static class WindowsBatteryReader
{
    public static BatterySnapshot Capture()
    {
        if (!OperatingSystem.IsWindows()) return BatterySnapshot.Empty;
        var power = ReadPowerStatus();
        var basic = BatterySnapshot.FromReadings(power);
        if (basic.HasBattery != true) return basic;
        try { return BatterySnapshot.FromReadings(power, ReadDevices()); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return basic; }
    }

    public static PowerStatusReading ReadPowerStatus()
    {
        if (!OperatingSystem.IsWindows() || !GetSystemPowerStatus(out var status)) return default;
        return new(true, status.BatteryFlag, status.ACLineStatus, status.BatteryLifePercent);
    }

    // Microsoft documents this device enumeration and tagged query sequence:
    // https://learn.microsoft.com/windows/win32/power/enumerating-battery-devices
    // https://learn.microsoft.com/windows/win32/power/battery-information-str
    private static IReadOnlyList<BatteryDeviceReading>? ReadDevices()
    {
        var batteryGuid = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
        using var devices = SetupDiGetClassDevs(ref batteryGuid, null, IntPtr.Zero, 0x12); // present + device interface
        if (devices.IsInvalid) return null;
        var readings = new List<BatteryDeviceReading>();
        for (uint index = 0; index < 100; index++)
        {
            var item = new DeviceInterfaceData { Size = Marshal.SizeOf<DeviceInterfaceData>() };
            if (!SetupDiEnumDeviceInterfaces(devices, IntPtr.Zero, ref batteryGuid, index, ref item))
                return Marshal.GetLastWin32Error() == 259 ? readings : null; // ERROR_NO_MORE_ITEMS
            SetupDiGetDeviceInterfaceDetail(devices, ref item, IntPtr.Zero, 0, out uint required, IntPtr.Zero);
            if (Marshal.GetLastWin32Error() != 122 || required < 6 || required > 65536) return null;
            IntPtr buffer = Marshal.AllocHGlobal((int)required);
            try
            {
                Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetail(devices, ref item, buffer, required, out _, IntPtr.Zero)) return null;
                string? path = Marshal.PtrToStringUni(IntPtr.Add(buffer, 4));
                if (string.IsNullOrEmpty(path)) return null;
                // QUERY_TAG / QUERY_INFORMATION require FILE_READ_ACCESS only.
                using var battery = CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (battery.IsInvalid) return null;
                uint wait = 0;
                if (!QueryTag(battery, 0x294040, ref wait, 4, out uint tag, 4, out uint tagBytes, IntPtr.Zero) || tagBytes != 4 || tag == 0) return null;
                var query = new QueryInformation { BatteryTag = tag }; // BatteryInformation = 0; AtRate = 0
                uint size = (uint)Marshal.SizeOf<BatteryInformation>();
                if (!QueryInformationNative(battery, 0x294044, ref query, 12, out var info, size, out uint bytes, IntPtr.Zero) || bytes != size) return null;
                readings.Add(new(info.Capabilities, info.DesignedCapacity, info.FullChargedCapacity, info.CycleCount));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null; // enumeration limit reached: do not imply a complete aggregate
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInterfaceData
    {
        public int Size;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct QueryInformation { public uint BatteryTag, InformationLevel; public int AtRate; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryInformation
    {
        public uint Capabilities;
        public byte Technology, Reserved1, Reserved2, Reserved3;
        public uint Chemistry, DesignedCapacity, FullChargedCapacity, DefaultAlert1, DefaultAlert2, CriticalBias, CycleCount;
    }
    private sealed class DeviceInfoHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public DeviceInfoHandle() : base(true) { }
        protected override bool ReleaseHandle() => SetupDiDestroyDeviceInfoList(handle);
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern DeviceInfoHandle SetupDiGetClassDevs(ref Guid guid, string? enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(DeviceInfoHandle devices, IntPtr data, ref Guid guid, uint index, ref DeviceInterfaceData item);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(DeviceInfoHandle devices, ref DeviceInterfaceData item, IntPtr detail, uint size, out uint required, IntPtr data);
    [DllImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devices);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryTag(SafeFileHandle device, uint code, ref uint wait, uint inputSize, out uint tag, uint outputSize, out uint returned, IntPtr overlapped);
    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationNative(SafeFileHandle device, uint code, ref QueryInformation query, uint inputSize, out BatteryInformation info, uint outputSize, out uint returned, IntPtr overlapped);
}
