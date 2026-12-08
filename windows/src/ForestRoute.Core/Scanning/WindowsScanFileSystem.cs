using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ForestRoute.Core.Scanning;

internal sealed class WindowsScanFileSystem : IScanFileSystem
{
    public FileEntry ReadEntry(string path)
    {
        if (Path.TrimEndingDirectorySeparator(path).Equals(
            Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path)!), StringComparison.OrdinalIgnoreCase))
        {
            uint attributes = NativeMethods.GetFileAttributesW(WindowsPath.Extended(path));
            if (attributes == uint.MaxValue) throw LastError();
            return new FileEntry(path, (FileAttributes)attributes, 0, 0);
        }

        using var find = Find(WindowsPath.Extended(path), out var data);
        if (find.IsInvalid) throw LastError();
        return ToEntry(data);
    }

    public IEnumerable<FileEntry> Enumerate(string directory, CancellationToken cancellationToken)
    {
        if (ScanPolicy.IsNotLocal(ReadEntry(directory).Attributes))
            throw new IOException("Directory is not local; it was not enumerated.");
        // Recheck queued directories without following the final component. Omitting
        // FILE_SHARE_DELETE holds that directory's name stable during its enumeration.
        using var guard = Open(directory, share: 3);
        if (!NativeMethods.GetAttributeTagInfo(guard, 9, out var attributes, 8)) throw LastError();
        if (attributes.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Directory changed into a reparse point; it was not followed.");
        if (ScanPolicy.IsNotLocal(attributes.Attributes))
            throw new IOException("Directory changed into an online-only item; it was not enumerated.");
        if (!attributes.Attributes.HasFlag(FileAttributes.Directory))
            throw new IOException("Directory was replaced by a file during the scan.");

        cancellationToken.ThrowIfCancellationRequested();
        using var find = Find(WindowsPath.Extended(Path.Combine(directory, "*")), out var data);
        if (find.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == 2) yield break; // Empty directory, not a failure.
            throw new Win32Exception(error);
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (data.Name is not "." and not "..") yield return ToEntry(data);
            if (NativeMethods.FindNextFileW(find, out data)) continue;
            int error = Marshal.GetLastPInvokeError();
            if (error != 18) throw new Win32Exception(error); // ERROR_NO_MORE_FILES
            break;
        }
    }

    public FileMetadata ReadMetadata(string path, FileEntry entry)
    {
        // Enumeration already supplies all we need for not-local entries. Do not
        // even open an attribute handle or ask a provider for resident size here.
        if (ScanPolicy.IsNotLocal(entry.Attributes)) return new FileMetadata(0);
        if (entry.IsReparse && (entry.IsDirectory || ScanPolicy.IsNameSurrogate(entry.ReparseTag)))
            return new FileMetadata(0, ReparseTarget: TryReadTarget(path, entry.ReparseTag));

        // Attribute-only access + OPEN_REPARSE_POINT / OPEN_NO_RECALL: never read file
        // content or request hydration, and never open a symlink's target for sizing.
        using var handle = Open(path);
        if (!NativeMethods.GetAttributeTagInfo(handle, 9, out var current, 8))
            return new FileMetadata(null, Error: Error(path, "FileAttributeTagInfo"));
        if (ScanPolicy.IsNotLocal(current.Attributes))
            return new FileMetadata(0, Attributes: current.Attributes);
        ScanError? error = null;
        long? allocation = null;
        long? logical = null;
        uint links = 1;
        if (NativeMethods.GetStandardInfo(handle, 1, out var standard, 24))
        {
            allocation = standard.AllocationSize >= 0 ? standard.AllocationSize : null;
            logical = standard.EndOfFile >= 0 ? standard.EndOfFile : null;
            links = standard.NumberOfLinks;
        }
        else error = Error(path, "FileStandardInfo");

        FileIdentity? identity = null;
        if (NativeMethods.GetIdInfo(handle, 18, out var id, 24))
            identity = new FileIdentity(id.VolumeSerial, id.Low, id.High);
        else if (NativeMethods.GetFileInformationByHandle(handle, out var legacy))
        {
            identity = new FileIdentity(legacy.VolumeSerial,
                ((ulong)legacy.FileIndexHigh << 32) | legacy.FileIndexLow, 0);
            links = legacy.NumberOfLinks;
        }
        else error ??= Error(path, "File identity");

        if (entry.IsDirectory) return new FileMetadata(0, identity, Error: error);

        bool cloud = ScanPolicy.IsCloud(entry.ReparseTag, entry.Attributes);
        if (cloud || (entry.Attributes & (FileAttributes.SparseFile | FileAttributes.Compressed)) != 0)
        {
            // AllocationSize alone can describe logical allocation for sparse files.
            // Cloud Files supplies the actual resident bytes; legacy providers and
            // sparse/compressed files use the handle's physical compression size.
            if (cloud && TryCloudSize(handle, out long resident)) allocation = resident;
            else if (NativeMethods.GetCompressionInfo(handle, 8, out var compressed, 16) &&
                compressed.CompressedFileSize >= 0)
                allocation = compressed.CompressedFileSize;
            else
            {
                allocation = null; // Never substitute logical size for resident bytes.
                error ??= Error(path, "Local allocation");
            }
        }
        return new FileMetadata(allocation, identity, links, Error: error, LogicalSize: logical);
    }

    private static SafeFindHandle Find(string pattern, out NativeMethods.FindData data) =>
        // P2.1 will benchmark LARGE_FETCH and the default four directory workers on this PC.
        NativeMethods.FindFirstFileExW(pattern, NativeMethods.FindExInfoBasic, out data,
            NativeMethods.FindExSearchNameMatch, IntPtr.Zero, NativeMethods.LargeFetch);

    private static SafeFileHandle Open(string path, uint share = 7)
    {
        var handle = NativeMethods.CreateFileW(WindowsPath.Extended(path), NativeMethods.ReadAttributes,
            share, IntPtr.Zero, NativeMethods.OpenExisting,
            NativeMethods.BackupSemantics | NativeMethods.OpenReparsePoint | NativeMethods.OpenNoRecall,
            IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = LastError();
        handle.Dispose();
        throw error;
    }

    private static bool TryCloudSize(SafeFileHandle handle, out long size)
    {
        // Fixed header + CF_PLACEHOLDER_MAX_FILE_IDENTITY_LENGTH (4096).
        byte[] info = new byte[4160];
        try
        {
            int result = NativeMethods.CfGetPlaceholderInfo(handle, 1, info, (uint)info.Length, out uint returned);
            if ((result == 0 || result == unchecked((int)0x800700EA)) && returned >= 8)
            {
                size = BitConverter.ToInt64(info, 0);
                return size >= 0;
            }
        }
        catch (DllNotFoundException) { } // Cloud Files is optional on some Windows editions.
        catch (EntryPointNotFoundException) { }
        size = 0;
        return false;
    }

    private static string? TryReadTarget(string path, uint tag)
    {
        if (tag is not ScanPolicy.MountPointTag and not ScanPolicy.SymlinkTag) return null;
        try
        {
            using var handle = Open(path);
            byte[] buffer = new byte[16 * 1024];
            if (!NativeMethods.DeviceIoControl(handle, 0x000900A8, IntPtr.Zero, 0,
                buffer, (uint)buffer.Length, out uint returned, IntPtr.Zero)) return null;
            return ParseTarget(buffer.AsSpan(0, (int)returned));
        }
        catch (Win32Exception) { return null; } // Target text is optional; no target resolution.
    }

    internal static string? ParseTarget(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 16) return null;
        uint tag = BitConverter.ToUInt32(buffer);
        int baseOffset = tag switch { ScanPolicy.MountPointTag => 16, ScanPolicy.SymlinkTag => 20, _ => -1 };
        if (baseOffset < 0 || buffer.Length < baseOffset) return null;
        int offset = BitConverter.ToUInt16(buffer[12..]);
        int length = BitConverter.ToUInt16(buffer[14..]);
        if (length == 0)
        {
            offset = BitConverter.ToUInt16(buffer[8..]);
            length = BitConverter.ToUInt16(buffer[10..]);
        }
        if ((offset & 1) != 0 || (length & 1) != 0 || baseOffset + offset + length > buffer.Length) return null;
        return Encoding.Unicode.GetString(buffer.Slice(baseOffset + offset, length));
    }

    private static FileEntry ToEntry(NativeMethods.FindData data) => new(data.Name, data.Attributes,
        data.Attributes.HasFlag(FileAttributes.ReparsePoint) ? data.ReparseTag : 0,
        ((long)data.SizeHigh << 32) | data.SizeLow)
        { LastModifiedUtc = ReadTimestamp(data.LastWriteTime), LastAccessUtc = ReadTimestamp(data.LastAccessTime),
          CreatedUtc = ReadTimestamp(data.CreationTime) };

    // Reuse enumeration metadata: no extra file opens, target traversal or cloud recall.
    private static DateTimeOffset? ReadTimestamp(NativeMethods.FileTime value)
    {
        long fileTime = ((long)value.High << 32) | value.Low;
        try { return fileTime > 0 ? new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)) : null; }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static Win32Exception LastError() => new(Marshal.GetLastPInvokeError());
    private static ScanError Error(string path, string operation)
    {
        var error = LastError();
        return new ScanError(path, operation, error.NativeErrorCode, error.Message);
    }
}
