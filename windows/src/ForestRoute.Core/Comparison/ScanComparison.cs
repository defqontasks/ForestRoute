using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Comparison;

public enum ScanChangeKind { Added, Removed, Grown }

public sealed record ScanChange(string RelativePath, bool IsDirectory, ScanChangeKind Kind,
    long? BeforeBytes, long? AfterBytes)
{
    public string PathText => RelativePath.Length == 0 ? "(scan root)" : RelativePath;
    public string TypeText => IsDirectory ? "Folder" : "File";
    public string ChangeText => Kind.ToString();
    public long? DeltaBytes => BeforeBytes.HasValue && AfterBytes.HasValue ? AfterBytes - BeforeBytes : null;
    public string BeforeText => BeforeBytes is { } size ? SizeText.Format(size) : "Unknown";
    public string AfterText => AfterBytes is { } size ? SizeText.Format(size) : "Unknown";
    public string DeltaText => DeltaBytes is { } delta ? (delta < 0 ? "-" : "+") + SizeText.Format(Math.Abs(delta)) : "Unknown";
}

public sealed record ScanComparisonResult(IReadOnlyList<ScanChange> Changes, int UncertainEntries,
    long? BeforeBytes, long? AfterBytes)
{
    public int Added => Changes.Count(row => row.Kind == ScanChangeKind.Added);
    public int Removed => Changes.Count(row => row.Kind == ScanChangeKind.Removed);
    public int Grown => Changes.Count(row => row.Kind == ScanChangeKind.Grown);
}

public static class ScanComparison
{
    public static ScanComparisonResult Compare(SavedScanSnapshot before, SavedScanSnapshot after,
        CancellationToken token = default)
    {
        var oldEntries = before.Validate(token);
        var newEntries = after.Validate(token);
        if (!SavedScanSnapshot.NormalizeRoot(before.Root).Equals(SavedScanSnapshot.NormalizeRoot(after.Root), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose snapshots of the same folder or drive.");
        if (before.SkipSystemDirectories != after.SkipSystemDirectories ||
            !ScanExclusions.Normalize(before.Exclusions).SequenceEqual(ScanExclusions.Normalize(after.Exclusions), StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("These snapshots use different exclusions. Scan again with the same scan settings.");
        var oldSizes = Sizes(oldEntries, token);
        var newSizes = Sizes(newEntries, token);
        List<ScanChange> changes = [];
        int uncertain = 0;
        foreach (var (path, entry) in oldEntries)
        {
            token.ThrowIfCancellationRequested();
            if (!newEntries.TryGetValue(path, out var next) || next.IsDirectory != entry.IsDirectory)
            {
                if (next is not null || AbsenceKnown(path, newEntries))
                    changes.Add(new(path, entry.IsDirectory, ScanChangeKind.Removed, oldSizes[path], 0));
                else uncertain++;
            }
            else if (oldSizes[path] is { } oldSize && newSizes[path] is { } newSize)
            {
                if (newSize > oldSize) changes.Add(new(next.RelativePath, next.IsDirectory, ScanChangeKind.Grown, oldSize, newSize));
            }
            else uncertain++;
        }
        foreach (var (path, entry) in newEntries)
        {
            token.ThrowIfCancellationRequested();
            if (!oldEntries.TryGetValue(path, out var previous) || previous.IsDirectory != entry.IsDirectory)
            {
                if (previous is not null || AbsenceKnown(path, oldEntries))
                    changes.Add(new(path, entry.IsDirectory, ScanChangeKind.Added, 0, newSizes[path]));
                else uncertain++;
            }
        }
        token.ThrowIfCancellationRequested();
        // A folder includes its descendants. Rows are intentionally not summed together.
        var ordered = changes.OrderBy(row => row.Kind).ThenByDescending(row => Math.Abs(row.DeltaBytes ?? 0))
            .ThenBy(row => row.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
        return new(Array.AsReadOnly(ordered), uncertain, oldSizes[""], newSizes[""]);
    }

    private static bool AbsenceKnown(string path, Dictionary<string, SavedScanEntry> entries)
    {
        while (path.Length > 0)
        {
            path = SavedScanSnapshot.Parent(path);
            if (entries.TryGetValue(path, out var ancestor)) return !ancestor.IsDirectory || ancestor.ChildrenKnown;
        }
        return false;
    }

    private static Dictionary<string, long?> Sizes(Dictionary<string, SavedScanEntry> entries, CancellationToken token)
    {
        var sizes = new Dictionary<string, long?>(entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (path, entry) in entries)
            sizes.Add(path, entry.IsDirectory ? entry.ChildrenKnown ? 0L : null : entry.LogicalBytes);
        try
        {
            // Descendants always have longer paths: no recursion or dependence on file order.
            foreach (var path in entries.Keys.OrderByDescending(path => path.Length))
            {
                token.ThrowIfCancellationRequested();
                if (path.Length == 0) continue;
                string parent = SavedScanSnapshot.Parent(path);
                sizes[parent] = checked(sizes[parent] + sizes[path]);
            }
        }
        catch (OverflowException ex) { throw new InvalidDataException("Scan snapshot sizes exceed the supported range.", ex); }
        return sizes;
    }
}
