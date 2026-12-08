using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Comparison;

/// <summary>Relative paths use backslashes; the empty path represents the scan root.
/// Directory sizes are calculated from file names, not stored or identity-deduplicated.
/// ChildrenKnown is false for skipped or unreadable directories.</summary>
public sealed record SavedScanEntry(string RelativePath, bool IsDirectory, long? LogicalBytes, bool ChildrenKnown);

public sealed record SavedScanSnapshot(int Version, string Root, DateTimeOffset CapturedAtUtc,
    bool SkipSystemDirectories, IReadOnlyList<string> Exclusions, IReadOnlyList<SavedScanEntry> Entries)
{
    public const int CurrentVersion = 1;

    internal static SavedScanSnapshot Capture(string root, IEnumerable<ScanNode> nodes,
        ScanOptions options, DateTimeOffset completedAt, CancellationToken token)
    {
        root = NormalizeRoot(root);
        string prefix = root.TrimEnd('\\') + "\\";
        List<SavedScanEntry> entries = [];
        foreach (var node in nodes)
        {
            token.ThrowIfCancellationRequested();
            string path = NormalizeRoot(node.Path);
            string relative = path.Equals(root, StringComparison.OrdinalIgnoreCase) ? "" :
                path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path[prefix.Length..] :
                throw new InvalidDataException("A scan entry is outside its root.");
            // Logical length remains known when only allocation/identity is unavailable.
            // Metadata failures and skipped file targets are deliberately unknown.
            long? size = node.IsDirectory ? 0 : node.Error is not null || node.SkipReason != SkipReason.None
                ? null : node.LogicalSize;
            entries.Add(new(relative, node.IsDirectory, size,
                !node.IsDirectory || node.SkipReason == SkipReason.None));
        }
        var snapshot = new SavedScanSnapshot(CurrentVersion, root, completedAt, options.SkipSystemDirectories,
            Array.AsReadOnly(ScanExclusions.Normalize(options.Exclusions)), entries.AsReadOnly());
        snapshot.Validate(token);
        return snapshot;
    }

    internal Dictionary<string, SavedScanEntry> Validate(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (Version != CurrentVersion) throw new InvalidDataException("Unsupported scan snapshot version.");
        if (string.IsNullOrWhiteSpace(Root) || !Path.IsPathFullyQualified(ExplorerPaths.Display(Root)) ||
            CapturedAtUtc == default || Exclusions is null || Exclusions.Any(rule => rule is null) ||
            Entries is not { Count: > 0 })
            throw new InvalidDataException("The scan snapshot is missing its root, date, policy or entries.");
        _ = NormalizeRoot(Root);
        var index = new Dictionary<string, SavedScanEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry is null || entry.RelativePath is null || entry.LogicalBytes < 0 ||
                entry.IsDirectory && entry.LogicalBytes != 0 || !entry.IsDirectory && !entry.ChildrenKnown ||
                entry.RelativePath.IndexOfAny(['/', ':', '*', '?', '\0', '"', '<', '>', '|']) >= 0 ||
                entry.RelativePath.Length > 0 && entry.RelativePath.Split('\\').Any(part => part is "" or "." or "..") ||
                !index.TryAdd(entry.RelativePath, entry))
                throw new InvalidDataException("The scan snapshot contains an invalid or duplicate entry.");
        }
        if (!index.TryGetValue("", out var root) || !root.IsDirectory)
            throw new InvalidDataException("The scan snapshot must contain its root folder.");
        foreach (var entry in Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.RelativePath.Length > 0 &&
                (!index.TryGetValue(Parent(entry.RelativePath), out var parent) || !parent.IsDirectory))
                throw new InvalidDataException("A scan snapshot entry has no parent folder.");
        }
        return index;
    }

    internal static string Parent(string relativePath)
    {
        int separator = relativePath.LastIndexOf('\\');
        return separator < 0 ? "" : relativePath[..separator];
    }

    internal static string NormalizeRoot(string root) =>
        WindowsPath.Normalize(ExplorerPaths.Display(root));
}
