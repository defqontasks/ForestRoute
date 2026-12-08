using System.Globalization;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Exploration;

public sealed record LargestFileRow(long Id, string Path, long LogicalBytes, long? AllocatedBytes,
    DateTimeOffset? LastModifiedUtc)
{
    public string LogicalText => SizeText.Format(LogicalBytes);
    public string AllocatedText => AllocatedBytes is { } bytes ? SizeText.Format(bytes) : "Unknown";
    public string TypeText => System.IO.Path.GetExtension(Path) is { Length: > 0 } extension
        ? extension.ToUpperInvariant() : "No extension";
    public string LastModifiedText => LastModifiedUtc?.ToLocalTime().ToString("dd MMM yyyy HH:mm", CultureInfo.CurrentCulture) ?? "Unknown";
    public override string ToString() => Path;
}

// Owned by the explorer's worker, alongside the scan tree. Updating the ordered index is
// O(log files); producing a frame stops after N distinct files (or the end of the index).
internal sealed class LargestFilesIndex
{
    internal const int DefaultLimit = 100;
    internal const int MaximumLimit = 10000;
    private readonly SortedSet<ScanNode> _files = new(Comparer<ScanNode>.Create((left, right) =>
    {
        int order = right.LogicalSize.CompareTo(left.LogicalSize);
        // Prefer the name that owns the allocated-byte contribution over a hard-link alias.
        if (order == 0) order = left.Flags.HasFlag(NodeFlags.DuplicateHardLink)
            .CompareTo(right.Flags.HasFlag(NodeFlags.DuplicateHardLink));
        if (order == 0) order = StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
        if (order == 0) order = StringComparer.Ordinal.Compare(left.Path, right.Path);
        return order != 0 ? order : left.Id.CompareTo(right.Id);
    }));
    private IReadOnlyList<LargestFileRow>? _cached;
    private int _cachedLimit;

    public void Clear() { _files.Clear(); _cached = null; }

    public void Update(ScanNode node, ScanNode? previous = null)
    {
        bool changed = previous is not null && _files.Remove(previous);
        // Skipped symbolic links and excluded entries are not additional file data.
        if (!node.IsDirectory && node.SkipReason == SkipReason.None) changed |= _files.Add(node);
        if (changed) _cached = null;
    }

    public IReadOnlyList<LargestFileRow> Top(int limit)
    {
        if (limit is < 1 or > MaximumLimit) throw new ArgumentOutOfRangeException(nameof(limit));
        if (_cached is not null && _cachedLimit == limit) return _cached;
        HashSet<FileIdentity> seen = [];
        List<LargestFileRow> rows = [];
        foreach (ScanNode node in _files)
        {
            // Full identity includes volume serial and all 128 file-ID bits. Missing IDs
            // remain separate: matching names or sizes alone never prove a hard link.
            if (node.Identity is { } identity && !seen.Add(identity)) continue;
            rows.Add(new(node.Id, ExplorerPaths.Display(node.Path), node.LogicalSize,
                node.Flags.HasFlag(NodeFlags.DuplicateHardLink) ? null : node.AllocatedSize, node.LastModifiedUtc));
            if (rows.Count == limit) break;
        }
        _cachedLimit = limit;
        return _cached = rows.ToArray();
    }
}
