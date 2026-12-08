using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ForestRoute.Core.Scanning;
using Microsoft.Win32.SafeHandles;

namespace ForestRoute.Core.Privacy;

internal sealed record PrivacyBrowserLocation(string Id, string Name, string ProfileRoot, string? CacheProfileRoot,
    bool InstallationDetected);

/// <summary>Only standard, current-user profiles; never opens a database or reads browsing content.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsPrivacyPreview
{
    internal const int EntryLimit = 100_000;
    private readonly WindowsScanFileSystem _fs = new();
    private readonly List<PrivacyIssue> _issues = [];
    private int _entries;

    internal PrivacySnapshot Capture(IReadOnlyList<PrivacyBrowserLocation> browsers, RecycleBinPreview bin,
        CancellationToken token, int entryLimit = EntryLimit)
    {
        _issues.Clear(); _entries = 0;
        List<BrowserPrivacyRow> rows = [];
        foreach (var browser in browsers)
        {
            token.ThrowIfCancellationRequested();
            var profileIssues = new List<PrivacyIssue>();
            var profiles = Profiles(browser.ProfileRoot, browser.Id != "firefox", profileIssues, token);
            var cacheProfiles = browser.CacheProfileRoot is { } cacheRoot
                ? Profiles(cacheRoot, false, profileIssues, token) : profiles;
            bool found = profiles.Count > 0 || cacheProfiles.Count > 0;
            foreach (var kind in Enum.GetValues<PrivacyDataKind>())
            {
                var files = new List<ScanNode>();
                var rowIssues = new List<PrivacyIssue>(profileIssues);
                var roots = kind == PrivacyDataKind.Cache ? cacheProfiles : profiles;
                try
                {
                    foreach (string profile in roots)
                    {
                        token.ThrowIfCancellationRequested();
                        if (kind == PrivacyDataKind.Cache)
                        {
                            foreach (string folder in browser.Id == "firefox" ? new[] { "cache2", "startupCache" } : new[] { "Cache", "Code Cache", "GPUCache" })
                                Visit(Path.Combine(profile, folder), true, 0, files, rowIssues, token, entryLimit);
                        }
                        else
                        {
                            string database = browser.Id == "firefox" ? "places.sqlite" : "History";
                            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
                                Visit(Path.Combine(profile, database + suffix), false, 0, files, rowIssues, token, entryLimit);
                        }
                    }
                }
                catch (PreviewLimitException)
                { rowIssues.Add(new(browser.ProfileRoot, "Preview limit reached. Totals are incomplete; this row cannot be cleaned.")); }
                bool partial = rowIssues.Count > 0;
                string note = !found
                    ? browser.InstallationDetected ? "Browser installed; no standard profile data found. Custom profiles are not scanned."
                        : "Browser not detected: no installation or standard profile data found. Custom profiles are not scanned."
                    : "Standard profiles only. Close this browser before cleanup.";
                if (partial) note = "Some locations could not be read or were skipped. Cleanup is unavailable for this row. " + rowIssues[0].Message;
                if (browser.Id == "firefox" && kind == PrivacyDataKind.History)
                    note += " Firefox history shares places.sqlite with bookmarks; the size includes both. Clear history locally in Firefox with Ctrl+Shift+Delete. This row is preview-only.";
                else if (kind == PrivacyDataKind.History)
                    note += " Database files, including local download history; counts are files, not visits.";
                else note += " Counts are local files, not cache records.";
                rows.Add(new(browser.Id, browser.Name, kind,
                    partial ? PrivacyAvailability.Partial : found || browser.InstallationDetected ? PrivacyAvailability.Available : PrivacyAvailability.Missing,
                    files.AsReadOnly(), partial && files.Count == 0 ? null : found || browser.InstallationDetected || files.Count > 0 ? files.Sum(file => file.LogicalSize) : null, note));
                _issues.AddRange(rowIssues);
            }
        }
        return new(rows.AsReadOnly(), _issues.Distinct().Take(100).ToArray(), bin);
    }

    private List<string> Profiles(string root, bool chromium, List<PrivacyIssue> issues, CancellationToken token)
    {
        var profiles = new List<string>();
        try
        {
            using var guard = PrivacyDirectoryGuard.Open(root);
            foreach (var entry in _fs.Enumerate(root, token))
            {
                token.ThrowIfCancellationRequested();
                if (++_entries > EntryLimit) { issues.Add(new(root, "Profile discovery limit reached.")); break; }
                if (!entry.IsDirectory || chromium && entry.Name != "Default" && !entry.Name.StartsWith("Profile ", StringComparison.Ordinal)) continue;
                if (profiles.Count >= 100) { issues.Add(new(root, "Profile limit reached; some profiles were not previewed.")); break; }
                profiles.Add(Path.Combine(root, entry.Name));
            }
        }
        catch (Exception ex) when (IsMissing(ex)) { }
        catch (Exception ex) when (IsReadFailure(ex)) { issues.Add(new(root, ex.Message)); }
        return profiles;
    }

    private void Visit(string path, bool directory, int depth, List<ScanNode> files,
        List<PrivacyIssue> issues, CancellationToken token, int limit)
    {
        token.ThrowIfCancellationRequested();
        if (++_entries > limit || depth > 32) throw new PreviewLimitException();
        try
        {
            using var guard = PrivacyDirectoryGuard.Open(directory ? path : Path.GetDirectoryName(path)!);
            if (directory)
            {
                foreach (var entry in _fs.Enumerate(path, token))
                {
                    if ((entry.Attributes & PrivacyDirectoryGuard.UnsafeAttributes) != 0 || entry.ReparseTag != 0)
                    { AddIssue(issues, Path.Combine(path, entry.Name), "Link or cloud-only item skipped; nothing was downloaded."); continue; }
                    Visit(Path.Combine(path, entry.Name), entry.IsDirectory, depth + 1, files, issues, token, limit);
                }
                return;
            }
            var item = _fs.ReadEntry(path);
            if (item.IsDirectory || item.ReparseTag != 0 || (item.Attributes & PrivacyDirectoryGuard.UnsafeAttributes) != 0)
            { AddIssue(issues, path, "Link, directory or cloud-only item skipped."); return; }
            var metadata = _fs.ReadMetadata(path, item);
            if (metadata.Error is not null || metadata.Identity is null || metadata.LogicalSize is null || metadata.LinkCount != 1)
            { AddIssue(issues, path, metadata.Error?.Message ?? "File identity, size or unique link could not be verified."); return; }
            files.Add(new(files.Count + 1, null, path, item.Name, NodeFlags.None, 0, null, metadata.Identity,
                metadata.LogicalSize.Value, metadata.LogicalSize.Value, metadata.AllocatedSize, null, SkipReason.None, null)
            { Attributes = item.Attributes, LastModifiedUtc = item.LastModifiedUtc, CreatedUtc = item.CreatedUtc });
        }
        catch (Exception ex) when (IsMissing(ex)) { }
        catch (Exception ex) when (IsReadFailure(ex)) { AddIssue(issues, path, ex.Message); }
    }
    private static void AddIssue(List<PrivacyIssue> issues, string path, string message)
    { if (issues.Count < 50) issues.Add(new(path, message)); }
    private static bool IsMissing(Exception ex) => ex is FileNotFoundException or DirectoryNotFoundException || ex is Win32Exception { NativeErrorCode: 2 or 3 };
    private static bool IsReadFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException;
    private sealed class PreviewLimitException : Exception;
}

/// <summary>Keep every ancestor stable and refuse UNC/mapped network drives, links and cloud placeholders.</summary>
[SupportedOSPlatform("windows")]
internal sealed class PrivacyDirectoryGuard : IDisposable
{
    internal const FileAttributes UnsafeAttributes = FileAttributes.ReparsePoint | FileAttributes.Offline |
        (FileAttributes)ScanPolicy.RecallOnOpen | (FileAttributes)ScanPolicy.RecallOnDataAccess;
    private readonly List<SafeFileHandle> _handles = [];
    internal static PrivacyDirectoryGuard Open(string directory)
    {
        var result = new PrivacyDirectoryGuard();
        try
        {
            string full = WindowsPath.Normalize(directory);
            string root = Path.GetPathRoot(full)!;
            if (full.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType != DriveType.Fixed)
                throw new IOException("Only local fixed-drive profiles are previewed. Network and removable locations are skipped.");
            string current = root;
            foreach (string component in full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Prepend(""))
            {
                current = Path.Combine(current, component);
                var handle = NativeMethods.CreateFileW(WindowsPath.Extended(current), NativeMethods.ReadAttributes, 3,
                    IntPtr.Zero, NativeMethods.OpenExisting, NativeMethods.BackupSemantics | NativeMethods.OpenReparsePoint | NativeMethods.OpenNoRecall, IntPtr.Zero);
                result._handles.Add(handle);
                if (handle.IsInvalid || !NativeMethods.GetAttributeTagInfo(handle, 9, out var info, 8))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (!info.Attributes.HasFlag(FileAttributes.Directory) || (info.Attributes & UnsafeAttributes) != 0)
                    throw new IOException("A profile folder is a link or cloud-only location; it was not followed or downloaded.");
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }
    public void Dispose() { for (int i = _handles.Count - 1; i >= 0; i--) _handles[i].Dispose(); }
}
