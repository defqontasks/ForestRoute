using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ForestRoute.Core.Duplicates;
using ForestRoute.Core.Scanning;
using Microsoft.Win32.SafeHandles;

namespace ForestRoute.Core.Cleanups;

[SupportedOSPlatform("windows")]
public sealed class WindowsCleanupService
{
    public IReadOnlyList<CleanupTarget> Targets { get; } = Array.AsReadOnly(new[]
    {
        new CleanupTarget(CleanupKind.UserTemp, "User Temp",
            TempUnder(Environment.SpecialFolder.LocalApplicationData),
            "May remove app recovery or installer data. Close apps first; age does not prove a file is unused."),
        new CleanupTarget(CleanupKind.WindowsTemp, "Windows Temp",
            TempUnder(Environment.SpecialFolder.Windows),
            "May disrupt installers or services. Only accessible files with delete permission are offered; no elevation is requested."),
        new CleanupTarget(CleanupKind.RecycleBin, "Recycle Bin", null,
            "Emptying the bin permanently deletes its contents. To empty it with two confirmations, open Privacy > Advanced.")
    });

    private static string? TempUnder(Environment.SpecialFolder folder)
    {
        string root = Environment.GetFolderPath(folder);
        return Path.IsPathFullyQualified(root) ? Path.Combine(root, "Temp") : null;
    }

    public Task<CleanupPreview> InspectAsync(CleanupTarget target, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (target.IsReadOnly) return QueryRecycleBin(target);
        return new CleanupPlanner(new GuardedCleanupFileSystem(), (file, cutoff) =>
        { using var guard = OpenEligibleFile(file, cutoff); }).Scan(target, DateTimeOffset.UtcNow, token);
    }, token);

    public static async Task RecycleAsync(ScanNode file, DateTimeOffset cutoffUtc, IntPtr ownerWindow)
    {
        // Hold the validated names and deny writes until the existing Shell helper completes.
        using var guard = OpenEligibleFile(file, cutoffUtc);
        await WindowsRecycleBin.RecycleAsync(file, ownerWindow).ConfigureAwait(false);
    }

    private static GuardedScanFile OpenEligibleFile(ScanNode file, DateTimeOffset cutoff)
    {
        var guard = GuardedScanFile.Open(file, shareDelete: true);
        try
        {
            if (!NativeMethods.GetFileInformationByHandle(guard.Handle, out var info))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            long created = ((long)info.CreationTime.High << 32) | info.CreationTime.Low;
            long written = ((long)info.LastWriteTime.High << 32) | info.LastWriteTime.Low;
            if (((FileAttributes)info.Attributes & CleanupPolicy.ExcludedAttributes) != 0 || info.NumberOfLinks != 1 ||
                created <= 0 || created >= cutoff.ToFileTime() || written <= 0 || written >= cutoff.ToFileTime())
                throw new IOException("This file is no longer eligible. Inspect the tiles again.");
            // Request DELETE access without deleting, changing attributes or creating a probe file.
            using var permission = NativeMethods.CreateFileW(WindowsPath.Extended(file.Path), 0x00010000,
                7, IntPtr.Zero, NativeMethods.OpenExisting,
                NativeMethods.OpenReparsePoint | NativeMethods.OpenNoRecall, IntPtr.Zero);
            if (permission.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
            return guard;
        }
        catch { guard.Dispose(); throw; }
    }

    private static CleanupPreview QueryRecycleBin(CleanupTarget target)
    {
        var info = new RecycleBinInfo { Size = (uint)Marshal.SizeOf<RecycleBinInfo>() };
        int result = SHQueryRecycleBinW(null, ref info);
        return result >= 0 && info.Bytes >= 0 && info.Items >= 0
            ? new(target, DateTimeOffset.UtcNow, [], info.Bytes, info.Items, 0, [], true)
            : new(target, DateTimeOffset.UtcNow, [], null, 0, 0,
                [$"Recycle Bin size is unavailable (0x{result:X8})."], false);
    }

    // shellapi.h uses normal alignment on _WIN64 (both supported app targets: x64/ARM64).
    [StructLayout(LayoutKind.Sequential)]
    internal struct RecycleBinInfo { public uint Size; public long Bytes; public long Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHQueryRecycleBinW(string? root, ref RecycleBinInfo info);

    // Hold every ancestor stable during enumeration, rejecting links even above the target root.
    private sealed class GuardedCleanupFileSystem : IScanFileSystem
    {
        private readonly WindowsScanFileSystem _inner = new();
        public FileEntry ReadEntry(string path) => _inner.ReadEntry(path);
        public FileMetadata ReadMetadata(string path, FileEntry entry) => _inner.ReadMetadata(path, entry);
        public IEnumerable<FileEntry> Enumerate(string directory, CancellationToken token)
        {
            List<SafeFileHandle> parents = [];
            try
            {
                string path = WindowsPath.Normalize(directory);
                string root = Path.GetPathRoot(path)!;
                string current = root;
                foreach (string component in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Prepend(""))
                {
                    token.ThrowIfCancellationRequested();
                    current = Path.Combine(current, component);
                    var handle = NativeMethods.CreateFileW(WindowsPath.Extended(current), NativeMethods.ReadAttributes,
                        3, IntPtr.Zero, NativeMethods.OpenExisting,
                        NativeMethods.BackupSemantics | NativeMethods.OpenReparsePoint | NativeMethods.OpenNoRecall, IntPtr.Zero);
                    parents.Add(handle);
                    if (handle.IsInvalid || !NativeMethods.GetAttributeTagInfo(handle, 9, out var attributes, 8))
                        throw new Win32Exception(Marshal.GetLastPInvokeError());
                    if (!attributes.Attributes.HasFlag(FileAttributes.Directory) ||
                        (attributes.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline |
                            (FileAttributes)ScanPolicy.RecallOnOpen | (FileAttributes)ScanPolicy.RecallOnDataAccess)) != 0)
                        throw new IOException("A parent is a link or cloud folder; it was not followed.");
                }
                foreach (var entry in _inner.Enumerate(path, token)) yield return entry;
            }
            finally { for (int i = parents.Count - 1; i >= 0; i--) parents[i].Dispose(); }
        }
    }
}
