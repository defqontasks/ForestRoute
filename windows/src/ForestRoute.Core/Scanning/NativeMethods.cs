using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ForestRoute.Core.Scanning;

internal static class NativeMethods
{
    internal const uint ReadAttributes = 0x80;
    internal const uint OpenExisting = 3;
    internal const uint BackupSemantics = 0x02000000;
    internal const uint OpenReparsePoint = 0x00200000;
    internal const uint OpenNoRecall = 0x00100000;
    internal const uint LargeFetch = 2;
    internal const int FindExInfoBasic = 1;
    internal const int FindExSearchNameMatch = 0;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern SafeFindHandle FindFirstFileExW(string fileName, int infoLevel,
        out FindData data, int searchOp, IntPtr searchFilter, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FindNextFileW(SafeFindHandle handle, out FindData data);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FindClose(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(string name, uint access, uint shareMode,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern uint GetFileAttributesW(string name);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetStandardInfo(SafeFileHandle handle, int infoClass,
        out StandardInfo info, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetIdInfo(SafeFileHandle handle, int infoClass,
        out IdInfo info, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetAttributeTagInfo(SafeFileHandle handle, int infoClass,
        out AttributeTagInfo info, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCompressionInfo(SafeFileHandle handle, int infoClass,
        out CompressionInfo info, uint size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleInfo info);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input,
        uint inputSize, [Out] byte[] output, uint outputSize, out uint returned, IntPtr overlapped);

    [DllImport("cldapi.dll", ExactSpelling = true)]
    internal static extern int CfGetPlaceholderInfo(SafeFileHandle handle, int infoClass,
        [Out] byte[] info, uint size, out uint returned);

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime { internal uint Low, High; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct FindData
    {
        internal FileAttributes Attributes;
        internal FileTime CreationTime, LastAccessTime, LastWriteTime;
        internal uint SizeHigh, SizeLow, ReparseTag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] internal string AlternateName;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct StandardInfo
    {
        internal long AllocationSize, EndOfFile;
        internal uint NumberOfLinks;
        internal byte DeletePending, Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IdInfo { internal ulong VolumeSerial, Low, High; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AttributeTagInfo { internal FileAttributes Attributes; internal uint ReparseTag; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CompressionInfo
    {
        internal long CompressedFileSize;
        internal ushort CompressionFormat;
        internal byte CompressionUnitShift, ChunkShift, ClusterShift, Reserved1, Reserved2, Reserved3;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ByHandleInfo
    {
        internal uint Attributes;
        internal FileTime CreationTime, LastAccessTime, LastWriteTime;
        internal uint VolumeSerial, SizeHigh, SizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }
}

internal sealed class SafeFindHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeFindHandle() : base(true) { }
    protected override bool ReleaseHandle() => NativeMethods.FindClose(handle);
}
