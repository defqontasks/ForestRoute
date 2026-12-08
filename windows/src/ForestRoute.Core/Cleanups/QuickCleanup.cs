using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Cleanups;

public enum CleanupKind { UserTemp, WindowsTemp, RecycleBin }

public sealed record CleanupTarget(CleanupKind Kind, string Title, string? Root, string RiskNote)
{
    public bool IsReadOnly => Kind == CleanupKind.RecycleBin;
}

/// <summary>An immutable preview. Only these exact file names may be submitted after confirmation.</summary>
public sealed record CleanupPreview(CleanupTarget Target, DateTimeOffset CutoffUtc,
    IReadOnlyList<ScanNode> Files, long? Bytes, long ItemCount, int Skipped,
    IReadOnlyList<string> Issues, bool Available)
{
    public bool CanClean => Available && !Target.IsReadOnly && Files.Count > 0;
    public string SizeText => Bytes is { } size ? Exploration.SizeText.Format(size) : "Unavailable";
    public string Summary => Target.IsReadOnly ? $"{ItemCount:N0} items already in the Recycle Bin" :
        $"{Files.Count:N0} eligible files · {Skipped:N0} entries skipped";
}

public static class CleanupPolicy
{
    public const int MinimumAgeDays = 7;
    internal const FileAttributes ExcludedAttributes = FileAttributes.Directory | FileAttributes.ReparsePoint |
        FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly | FileAttributes.Offline |
        (FileAttributes)ScanPolicy.RecallOnOpen | (FileAttributes)ScanPolicy.RecallOnDataAccess;

    public static bool IsEligible(CleanupTarget target, ScanNode file, DateTimeOffset cutoffUtc)
    {
        if (target.IsReadOnly || target.Root is null || file.Identity is null || file.Error is not null ||
            file.SkipReason != SkipReason.None || file.LogicalSize < 0 || file.ReparseTag != 0 ||
            (file.Flags & ~NodeFlags.SizeUnknown) != 0 || (file.Attributes & ExcludedAttributes) != 0 ||
            file.LastModifiedUtc is not { } modified || modified >= cutoffUtc ||
            file.CreatedUtc is not { } created || created >= cutoffUtc) return false;
        string root = WindowsPath.Normalize(target.Root) + "\\";
        string path = WindowsPath.Normalize(file.Path);
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Metadata-only, bounded discovery. Directories are never cleanup candidates.</summary>
internal sealed class CleanupPlanner(IScanFileSystem fileSystem, Action<ScanNode, DateTimeOffset> checkAccess)
{
    internal const int EntryLimit = 100_000;
    internal const int DepthLimit = 32;

    internal CleanupPreview Scan(CleanupTarget target, DateTimeOffset now, CancellationToken token,
        int entryLimit = EntryLimit)
    {
        var cutoff = now.AddDays(-CleanupPolicy.MinimumAgeDays);
        List<ScanNode> files = [];
        List<string> issues = [];
        int inspected = 0, skipped = 0;
        bool available = true;
        void Issue(string message) { if (issues.Count < 10) issues.Add(message); }

        void Visit(string directory, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > DepthLimit) throw new CleanupLimitException();
            try
            {
                foreach (var entry in fileSystem.Enumerate(directory, token))
                {
                    token.ThrowIfCancellationRequested();
                    if (++inspected > entryLimit) throw new CleanupLimitException();
                    string path = Path.Combine(directory, entry.Name);
                    if ((entry.Attributes & (CleanupPolicy.ExcludedAttributes & ~FileAttributes.Directory)) != 0 ||
                        entry.ReparseTag != 0) { skipped++; continue; }
                    if (entry.IsDirectory) { Visit(path, depth + 1); continue; }
                    // Avoid even opening recent files for metadata/access checks.
                    if (entry.LastModifiedUtc is not { } modified || modified >= cutoff ||
                        entry.CreatedUtc is not { } created || created >= cutoff) { skipped++; continue; }
                    try
                    {
                        var metadata = fileSystem.ReadMetadata(path, entry);
                        var node = new ScanNode(inspected, null, path, entry.Name,
                            metadata.LinkCount > 1 ? NodeFlags.HardLink : NodeFlags.None,
                            entry.ReparseTag, null, metadata.Identity, metadata.LogicalSize ?? entry.LogicalSize,
                            entry.LogicalSize, metadata.AllocatedSize, null, SkipReason.None, metadata.Error)
                        { Attributes = entry.Attributes, CreatedUtc = created, LastModifiedUtc = modified };
                        if (!CleanupPolicy.IsEligible(target, node, cutoff)) { skipped++; continue; }
                        checkAccess(node, cutoff);
                        files.Add(node);
                    }
                    catch (Exception ex) when (IsAccessFailure(ex)) { skipped++; Issue($"{path}: {ex.Message}"); }
                }
            }
            catch (Exception ex) when (IsAccessFailure(ex))
            {
                skipped++; Issue($"{directory}: {ex.Message}");
                if (depth == 0) { available = false; files.Clear(); }
            }
        }

        if (target.IsReadOnly || string.IsNullOrWhiteSpace(target.Root))
            return new(target, cutoff, [], null, 0, 0, ["This target cannot be cleaned."], false);
        try { Visit(WindowsPath.Normalize(target.Root), 0); }
        catch (CleanupLimitException)
        { available = false; files.Clear(); Issue("Safety scan limit reached; this tile is withheld. No files were changed."); }
        token.ThrowIfCancellationRequested();
        var ordered = files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        return new(target, cutoff, Array.AsReadOnly(ordered), available ? ordered.Sum(file => file.LogicalSize) : null,
            ordered.Length, skipped, issues.AsReadOnly(), available);
    }

    private sealed class CleanupLimitException : Exception;
    internal static bool IsAccessFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or
        System.ComponentModel.Win32Exception or System.Security.SecurityException;
}

public sealed record CleanupFailure(string Path, string Message);
public sealed record CleanupOutcome(int Recycled, int Remaining, bool Cancelled, IReadOnlyList<CleanupFailure> Failures);

public static class CleanupExecutor
{
    /// <summary>The UI supplies only explicitly selected previews and its confirmation result.</summary>
    public static async Task<CleanupOutcome> ExecuteAsync(IEnumerable<CleanupPreview> selected, bool confirmed,
        Func<ScanNode, DateTimeOffset, Task> recycle, CancellationToken token,
        IProgress<string>? progress = null)
    {
        var candidates = selected.Where(preview => preview.CanClean)
            .SelectMany(preview => preview.Files.Where(file => CleanupPolicy.IsEligible(preview.Target, file, preview.CutoffUtc))
                .Select(file => (File: file, preview.CutoffUtc)))
            .DistinctBy(item => WindowsPath.Normalize(item.File.Path), StringComparer.OrdinalIgnoreCase).ToArray();
        if (!confirmed) return new(0, candidates.Length, false, []);
        int recycled = 0, attempted = 0;
        List<CleanupFailure> failures = [];
        foreach (var candidate in candidates)
        {
            if (token.IsCancellationRequested) break;
            progress?.Report(candidate.File.Path);
            attempted++;
            try { await recycle(candidate.File, candidate.CutoffUtc).ConfigureAwait(false); recycled++; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { failures.Add(new(candidate.File.Path, ex.Message)); }
        }
        return new(recycled, candidates.Length - attempted, token.IsCancellationRequested, failures.AsReadOnly());
    }
}
