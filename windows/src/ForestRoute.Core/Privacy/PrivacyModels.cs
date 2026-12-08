using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Privacy;

public enum PrivacyDataKind { Cache, History }
public enum PrivacyAvailability { NotPreviewed, Available, Missing, Partial }
public sealed record PrivacyIssue(string Path, string Message);

/// <summary>Metadata only. Counts are local files, never invented cache entries or browsing visits.</summary>
public sealed record BrowserPrivacyRow(string BrowserId, string Browser, PrivacyDataKind Kind,
    PrivacyAvailability Availability, IReadOnlyList<ScanNode> Files, long? Bytes, string Note)
{
    public string Id => BrowserId + ":" + Kind;
    public bool CanClean => Availability == PrivacyAvailability.Available && Files.Count > 0 &&
        !(BrowserId == "firefox" && Kind == PrivacyDataKind.History);
    public string Size => Bytes is { } bytes ? SizeText.Format(bytes) : "Not available";
    public string Count => Bytes is null ? "—" : $"{Files.Count:N0} local {(Files.Count == 1 ? "file" : "files")}";
}

public sealed record RecycleBinPreview(long? Bytes, long? Items, string? Error = null)
{
    public string Summary => Bytes is { } bytes && Items is { } items
        ? $"{SizeText.Format(bytes)} · {items:N0} items already in the bin"
        : Error ?? "Size not previewed";
}

public sealed record PrivacySnapshot(IReadOnlyList<BrowserPrivacyRow> Rows,
    IReadOnlyList<PrivacyIssue> Issues, RecycleBinPreview RecycleBin)
{
    public static PrivacySnapshot Empty => new(
        new[] { ("edge", "Microsoft Edge"), ("chrome", "Google Chrome"), ("firefox", "Firefox") }
            .SelectMany(browser => Enum.GetValues<PrivacyDataKind>().Select(kind =>
                new BrowserPrivacyRow(browser.Item1, browser.Item2, kind, PrivacyAvailability.NotPreviewed,
                    [], null, "Preview Privacy Cleanup to check local files."))).ToArray(), [], new(null, null));
}

/// <summary>Selections belong to one preview. Refreshing always starts with an empty selection.</summary>
public sealed class PrivacySelection(PrivacySnapshot snapshot)
{
    private readonly HashSet<string> _selected = [];
    public IReadOnlyList<BrowserPrivacyRow> Selected => snapshot.Rows.Where(row => row.CanClean && _selected.Contains(row.Id)).ToArray();
    public void SetSelected(string id, bool selected)
    {
        if (selected && snapshot.Rows.Any(row => row.Id == id && row.CanClean)) _selected.Add(id);
        else _selected.Remove(id);
    }
    public bool IsSelected(string id) => _selected.Contains(id);
}

public enum PrivacyConfirmationKind { BrowserCleanup, RecentItems, EmptyRecycleBin, PermanentEmptyRecycleBin }
public sealed record PrivacyConfirmation(PrivacyConfirmationKind Kind, string Title, string Description,
    string AcceptText, IReadOnlyList<string>? Files = null);
public sealed record PrivacyActionResult(bool Attempted, bool Cancelled, int Recycled, int Failed, int Remaining,
    string Message, IReadOnlyList<string>? Issues = null);

public interface IPrivacyBackend
{
    Task<PrivacySnapshot> PreviewAsync(CancellationToken token);
    Task RecycleAsync(BrowserPrivacyRow row, ScanNode file, nint owner, CancellationToken token);
    Task ClearRecentItemsAsync(CancellationToken token);
    Task EmptyRecycleBinAsync(nint owner, CancellationToken token);
}

/// <summary>All mutations pass through these confirmation gates, including when using a fake backend.</summary>
public sealed class PrivacyActions(IPrivacyBackend backend)
{
    public async Task<PrivacyActionResult> CleanAsync(PrivacySelection selection,
        Func<PrivacyConfirmation, Task<bool>> confirm, nint owner, CancellationToken token)
    {
        var rows = selection.Selected.ToArray();
        var files = rows.SelectMany(row => row.Files.Select(file => (row, file)))
            .DistinctBy(pair => pair.file.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) return new(false, false, 0, 0, 0, "Nothing is selected.");
        token.ThrowIfCancellationRequested();
        var request = new PrivacyConfirmation(PrivacyConfirmationKind.BrowserCleanup,
            "Move selected browser files to Recycle Bin?",
            string.Join("\n", rows.Select(row => $"{row.Browser} · {row.Kind}: {row.Size} · {row.Count}")) +
            "\n\nClose the selected browsers, including background processes. History includes local download records in Edge and Chrome. Only the exact previewed files below will be recycled; changed or busy files will be skipped. Cookies, passwords and bookmarks are excluded.\n\nFiles can be restored from the Recycle Bin. Space is not freed until the bin is emptied separately. Browser sync may restore history later.",
            "Move to Recycle Bin", files.Select(pair => pair.file.Path).ToArray());
        if (!await confirm(request)) return new(false, true, 0, 0, files.Length, "Cancelled. No files were changed.");
        int recycled = 0, failed = 0, attempted = 0;
        List<string> issues = [];
        foreach (var (row, file) in files)
        {
            if (token.IsCancellationRequested) break;
            try { await backend.RecycleAsync(row, file, owner, token); recycled++; attempted++; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { failed++; attempted++; if (issues.Count < 30) issues.Add(file.Path + ": " + ex.Message); }
        }
        return new(attempted > 0, token.IsCancellationRequested, recycled, failed, files.Length - attempted,
            $"{recycled:N0} files sent to Recycle Bin; {failed:N0} failed/skipped; {files.Length - attempted:N0} not attempted. " +
            (token.IsCancellationRequested ? "Stopped. " : "") + "Refresh before another cleanup.", issues);
    }

    public async Task<PrivacyActionResult> ClearRecentAsync(Func<PrivacyConfirmation, Task<bool>> confirm, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!await confirm(new(PrivacyConfirmationKind.RecentItems, "Clear Windows recent items?",
            "Windows will clear the current user's recent-document list and automatic Recent/Frequent Jump List history through SHAddToRecentDocs. Original documents are kept. Pinned items, custom app lists and history maintained inside apps are outside this cleanup. Windows provides no undo for these list entries.", "Clear recent items")))
            return new(false, true, 0, 0, 0, "Cancelled. Recent items were not changed.");
        token.ThrowIfCancellationRequested();
        await backend.ClearRecentItemsAsync(token);
        return new(true, false, 0, 0, 0, "Windows was asked to clear recent documents and automatic Jump List history. This API does not return a cleared-item count. Original documents were kept.");
    }

    public async Task<PrivacyActionResult> EmptyBinAsync(Func<PrivacyConfirmation, Task<bool>> confirm, nint owner, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!await confirm(new(PrivacyConfirmationKind.EmptyRecycleBin, "Empty Recycle Bin?",
            "This affects all items currently in your Windows Recycle Bin on all drives, including items placed there by other apps. Preview totals can change. This is separate from the browser selection.", "Continue")))
            return new(false, true, 0, 0, 0, "Cancelled. The Recycle Bin was not emptied.");
        token.ThrowIfCancellationRequested();
        if (!await confirm(new(PrivacyConfirmationKind.PermanentEmptyRecycleBin, "Permanently delete everything in the Recycle Bin?",
            "This cannot be undone. Every item currently in your Recycle Bin will be permanently deleted. You will no longer be able to restore these items from the bin. This is not a secure erase or a full-disk wipe.", "Permanently empty")))
            return new(false, true, 0, 0, 0, "Cancelled. The Recycle Bin was not emptied.");
        token.ThrowIfCancellationRequested();
        await backend.EmptyRecycleBinAsync(owner, token);
        return new(true, false, 0, 0, 0, "Windows completed the request to empty your Recycle Bin. Refresh to read its current size.");
    }
}
