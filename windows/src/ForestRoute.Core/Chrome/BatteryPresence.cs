using System.Runtime.InteropServices;

namespace ForestRoute.Core.Chrome;

public static class BatteryPresence
{
    // Windows reports 128 for no system battery and 255 for unknown. AC power
    // alone says nothing about whether a battery is installed. Never guess from it.
    // https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-system_power_status
    public static bool IsPresent(bool querySucceeded, byte batteryFlag) =>
        querySucceeded && batteryFlag != byte.MaxValue && (batteryFlag & 128) == 0;

    public static bool Detect() => OperatingSystem.IsWindows() &&
        GetSystemPowerStatus(out var status) && IsPresent(true, status.BatteryFlag);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }
}
