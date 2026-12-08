using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ForestRoute.Core.Scanning;
using Microsoft.Win32.SafeHandles;

namespace ForestRoute.Core.Duplicates;

internal sealed class WindowsDuplicateContentReader : IDuplicateContentReader
{
    public string Hash(ScanNode node, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = GuardedScanFile.Open(node, readContent: true);
        using var stream = new FileStream(file.Handle, FileAccess.Read, 128 * 1024, isAsync: false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Reuse the large buffer across candidates instead of allocating on the LOH
        // for every same-size file in a large scan.
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int read;
            do
            {
                token.ThrowIfCancellationRequested();
                read = stream.Read(buffer);
                hash.AppendData(buffer, 0, read);
            } while (read != 0);
            file.Validate(node);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}

/// <summary>
/// Holds every ancestor open without share-delete, checking each before descending.
/// A directory replaced by a junction since the scan is rejected, never followed.
/// The leaf is opened without following reparse points and checked against scan metadata.
/// </summary>
internal sealed class GuardedScanFile : IDisposable
{
    private readonly List<SafeFileHandle> _parents = [];
    public SafeFileHandle Handle { get; private set; } = null!;

    public static GuardedScanFile Open(ScanNode node, bool readContent = false, bool shareDelete = false)
    {
        if (!DuplicateFinder.IsEligible(node)) throw new IOException("This scan entry cannot be safely verified. Run a new Disk Usage scan.");
        var result = new GuardedScanFile();
        try
        {
            string path = WindowsPath.Normalize(node.Path);
            string root = Path.GetPathRoot(path)!;
            string directory = root;
            string[] components = path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (components.Length == 0) throw new IOException("Select a file, not a drive.");
            for (int i = 0; i < components.Length; i++)
            {
                var parent = OpenHandle(directory, NativeMethods.ReadAttributes, 3);
                result._parents.Add(parent);
                var attributes = Attributes(parent);
                if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("A parent is a junction or other reparse point. It was not followed.");
                directory = Path.Combine(directory, components[i]);
            }
            result.Handle = OpenHandle(path, readContent ? 0x80000000u : NativeMethods.ReadAttributes, shareDelete ? 5u : 1u);
            result.Validate(node);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public void Validate(ScanNode node)
    {
        var attributes = Attributes(Handle);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline |
            (FileAttributes)0x40000 | (FileAttributes)0x400000)) != 0)
            throw new IOException("The file is a directory, reparse point or online-only item. It was skipped.");
        if (!NativeMethods.GetStandardInfo(Handle, 1, out var standard, 24) ||
            !NativeMethods.GetFileInformationByHandle(Handle, out var legacy)) throw LastError();
        FileIdentity identity = NativeMethods.GetIdInfo(Handle, 18, out var id, 24)
            ? new(id.VolumeSerial, id.Low, id.High)
            : new(legacy.VolumeSerial, ((ulong)legacy.FileIndexHigh << 32) | legacy.FileIndexLow, 0);
        long modified = ((long)legacy.LastWriteTime.High << 32) | legacy.LastWriteTime.Low;
        if (identity != node.Identity || standard.EndOfFile != node.LogicalSize ||
            (node.LastModifiedUtc is { } expected && expected.ToFileTime() != modified))
            throw new IOException("The file changed since the Disk Usage scan. Scan again before using this result.");
    }

    private static FileAttributes Attributes(SafeFileHandle handle)
    {
        if (!NativeMethods.GetAttributeTagInfo(handle, 9, out var attributes, 8)) throw LastError();
        return attributes.Attributes;
    }
    private static SafeFileHandle OpenHandle(string path, uint access, uint share)
    {
        var handle = NativeMethods.CreateFileW(WindowsPath.Extended(path), access, share, IntPtr.Zero,
            NativeMethods.OpenExisting, NativeMethods.BackupSemantics | NativeMethods.OpenReparsePoint |
            NativeMethods.OpenNoRecall, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = LastError(); handle.Dispose(); throw error;
    }
    private static Win32Exception LastError() => new(Marshal.GetLastPInvokeError());
    public void Dispose()
    {
        Handle?.Dispose();
        for (int i = _parents.Count - 1; i >= 0; i--) _parents[i].Dispose();
    }
}
