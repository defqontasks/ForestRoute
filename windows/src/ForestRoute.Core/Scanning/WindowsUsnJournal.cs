using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ForestRoute.Core.Scanning;

internal sealed record UsnJournalState(ulong JournalId, long FirstUsn, long NextUsn, long LowestValidUsn);
internal sealed record UsnProbe(string Volume, UsnJournalState? State, string? Failure = null);
internal sealed record UsnChange(ulong FileLow, ulong FileHigh, ulong ParentLow, ulong ParentHigh, long Usn, uint Reason);
internal sealed record UsnChanges(IReadOnlyList<UsnChange> Changes, string? Failure = null);
internal interface IUsnJournal
{
    UsnProbe Query(string root);
    UsnChanges Read(string volume, JournalCheckpoint checkpoint, long endUsn, CancellationToken token);
}

/// <summary>Read-only, opportunistic volume access. Never enables privileges or creates a journal.</summary>
internal sealed class WindowsUsnJournal : IUsnJournal
{
    internal const long MaxDeltaBytes = 64 * 1024 * 1024;
    private const uint QueryJournal = 0x000900F4, ReadJournal = 0x000900BB;

    public UsnProbe Query(string root)
    {
        string volume = Path.GetPathRoot(root) ?? root;
        try
        {
            var mount = new StringBuilder(32768);
            if (!GetVolumePathNameW(root, mount, (uint)mount.Capacity)) throw LastError();
            var name = new StringBuilder(1024);
            if (!GetVolumeNameForVolumeMountPointW(mount.ToString(), name, (uint)name.Capacity)) throw LastError();
            volume = name.ToString().TrimEnd('\\');
            var format = new StringBuilder(64);
            if (!GetVolumeInformationW(mount.ToString(), null, 0, out _, out _, out _, format, (uint)format.Capacity)) throw LastError();
            if (!format.ToString().Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                return new(volume, null, "USN refresh is available only on NTFS");
            using var handle = Open(volume);
            byte[] output = new byte[80];
            if (!NativeMethods.DeviceIoControl(handle, QueryJournal, IntPtr.Zero, 0, output, (uint)output.Length, out uint returned, IntPtr.Zero)) throw LastError();
            if (returned < 56) throw new IOException("Truncated USN journal information.");
            return new(volume, new(BitConverter.ToUInt64(output, 0), BitConverter.ToInt64(output, 8),
                BitConverter.ToInt64(output, 16), BitConverter.ToInt64(output, 24)));
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        { return new(volume, null, Describe(ex)); }
    }

    public UsnChanges Read(string volume, JournalCheckpoint checkpoint, long endUsn, CancellationToken token)
    {
        try
        {
            using var handle = Open(volume);
            // READ_USN_JOURNAL_DATA_V1: all reasons, no close-only filter, no waiting,
            // request V2/V3 records (64/128-bit identities). Unknown versions fall back.
            byte[] input = new byte[48];
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(8), uint.MaxValue);
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(32), checkpoint.JournalId);
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(40), 2);
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(42), 3);
            byte[] output = new byte[64 * 1024];
            List<UsnChange> changes = [];
            long cursor = checkpoint.LastUsn, bytes = 0;
            while (cursor < endUsn)
            {
                token.ThrowIfCancellationRequested();
                BinaryPrimitives.WriteInt64LittleEndian(input, cursor);
                if (!ReadControl(handle, ReadJournal, input, (uint)input.Length, output, (uint)output.Length, out uint returned, IntPtr.Zero)) throw LastError();
                bytes += returned;
                if (bytes > MaxDeltaBytes || changes.Count > 250_000)
                    return new([], "USN journal gap exceeds the incremental refresh limit");
                long next = ParseBuffer(output.AsSpan(0, checked((int)returned)), cursor, endUsn, changes);
                if (next <= cursor) throw new IOException("USN journal did not reach the requested checkpoint.");
                cursor = next;
            }
            // Detect a journal reset/truncation during the read before trusting any deltas.
            byte[] info = new byte[80];
            if (!NativeMethods.DeviceIoControl(handle, QueryJournal, IntPtr.Zero, 0, info, (uint)info.Length, out uint length, IntPtr.Zero)) throw LastError();
            if (length < 56 || BitConverter.ToUInt64(info, 0) != checkpoint.JournalId ||
                Math.Max(BitConverter.ToInt64(info, 8), BitConverter.ToInt64(info, 24)) > checkpoint.LastUsn)
                return new([], "USN journal changed or was truncated during refresh");
            return new(changes);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        { return new([], Describe(ex)); }
    }

    internal static long ParseBuffer(ReadOnlySpan<byte> buffer, long start, long end, List<UsnChange> changes)
    {
        if (buffer.Length < 8) throw new IOException("Truncated USN buffer.");
        long next = BinaryPrimitives.ReadInt64LittleEndian(buffer);
        for (int offset = 8; offset < buffer.Length;)
        {
            var record = buffer[offset..];
            if (record.Length < 8) throw new IOException("Truncated USN record.");
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(record);
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(record[4..]);
            int minimum = version switch { 2 => 60, 3 => 76, _ => throw new IOException("Unsupported USN record version.") };
            if (length < minimum || length > record.Length || (length & 7) != 0) throw new IOException("Invalid USN record length.");
            record = record[..(int)length];
            int usnOffset = version == 2 ? 24 : 40;
            long usn = BinaryPrimitives.ReadInt64LittleEndian(record[usnOffset..]);
            ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(record[(minimum - 4)..]);
            ushort nameOffset = BinaryPrimitives.ReadUInt16LittleEndian(record[(minimum - 2)..]);
            if (nameOffset < minimum || (nameLength & 1) != 0 || (nameOffset & 1) != 0 || nameOffset + nameLength > length)
                throw new IOException("Invalid USN filename bounds.");
            if (usn < start || usn >= next) throw new IOException("Invalid USN record position.");
            if (usn < end)
                changes.Add(new(BinaryPrimitives.ReadUInt64LittleEndian(record[8..]),
                    version == 3 ? BinaryPrimitives.ReadUInt64LittleEndian(record[16..]) : 0,
                    BinaryPrimitives.ReadUInt64LittleEndian(record[(version == 2 ? 16 : 24)..]),
                    version == 3 ? BinaryPrimitives.ReadUInt64LittleEndian(record[32..]) : 0,
                    usn, BinaryPrimitives.ReadUInt32LittleEndian(record[(usnOffset + 16)..])));
            offset += (int)length;
        }
        return next;
    }

    private static SafeFileHandle Open(string volume)
    {
        var handle = NativeMethods.CreateFileW(volume, 0x80000000, 7, IntPtr.Zero, NativeMethods.OpenExisting, 0, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = LastError(); handle.Dispose(); throw error;
    }
    private static Win32Exception LastError() => new(Marshal.GetLastPInvokeError());
    private static string Describe(Exception ex) => ex is Win32Exception { NativeErrorCode: 5 } or UnauthorizedAccessException
        ? "USN access denied; continuing without elevation" : "USN unavailable (" + ex.Message + ")";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string path, StringBuilder volume, uint length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mount, StringBuilder volume, uint length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationW(string root, StringBuilder? label, uint labelLength,
        out uint serial, out uint maxComponent, out uint flags, StringBuilder format, uint formatLength);
    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize,
        [Out] byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
}
