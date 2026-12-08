using System.Globalization;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Exploration;

public enum OldFileDateField { LastWrite, LastAccess }

/// <summary>Strictly before the cutoff instant. Missing dates never imply an old file.</summary>
public sealed record OldFilesFilter(OldFileDateField Field, DateTimeOffset CutoffUtc)
{
    public static OldFilesFilter OlderThanYears(OldFileDateField field, DateTimeOffset now, int years)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(years);
        return new(field, now.ToUniversalTime().AddYears(-years));
    }

    public DateTimeOffset? Timestamp(ScanNode node) => Field switch
    {
        OldFileDateField.LastWrite => node.LastModifiedUtc,
        OldFileDateField.LastAccess => node.LastAccessUtc,
        _ => throw new ArgumentOutOfRangeException(nameof(Field)),
    };

    public bool Matches(ScanNode node) => IsFile(node) && Timestamp(node) is { } date && date < CutoffUtc;

    internal static bool IsFile(ScanNode node) => !node.IsDirectory && node.SkipReason == SkipReason.None &&
        (!node.IsReparsePoint || !ScanPolicy.IsNameSurrogate(node.ReparseTag));
}

public sealed record OldFileRow(ScanNode Node, DateTimeOffset DateUtc)
{
    public long Id => Node.Id;
    public string Path => ExplorerPaths.Display(Node.Path);
    public string SizeText => Exploration.SizeText.Format(Node.LogicalSize);
    public string DateText => DateUtc.ToLocalTime().ToString("dd MMM yyyy HH:mm", CultureInfo.CurrentCulture);
    public override string ToString() => Path;
}

public sealed record OldFilesResult(long Generation, ExplorerState State, OldFilesFilter Filter,
    IReadOnlyList<OldFileRow> Files, int TotalFiles, int MissingDates, int Page)
{
    public const int PageSize = 200;
    public bool HasPrevious => Page > 0;
    public bool HasNext => (long)(Page + 1) * PageSize < TotalFiles;
    public string PageText => TotalFiles == 0 ? "0 files" :
        $"{Page * PageSize + 1:N0}–{Math.Min((Page + 1) * PageSize, TotalFiles):N0} of {TotalFiles:N0} files";

    // Runs on a worker over immutable scan nodes, outside the scanner/tree lock.
    // Names remain separate: a recycle action operates on one name, including hard links.
    internal static OldFilesResult Create(long generation, ExplorerState state, IEnumerable<ScanNode> nodes,
        OldFilesFilter filter, int page, IReadOnlySet<long>? excluded, CancellationToken token)
    {
        List<ScanNode> matches = [];
        int missing = 0;
        foreach (var node in nodes)
        {
            token.ThrowIfCancellationRequested();
            if (!OldFilesFilter.IsFile(node) || excluded?.Contains(node.Id) == true) continue;
            if (filter.Timestamp(node) is null) missing++;
            else if (filter.Matches(node)) matches.Add(node);
        }
        page = Math.Clamp(page, 0, Math.Max(0, (matches.Count - 1) / PageSize));
        var rows = matches.OrderBy(node => filter.Timestamp(node))
            .ThenBy(node => node.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(node => node.Path, StringComparer.Ordinal).ThenBy(node => node.Id)
            .Skip(page * PageSize).Take(PageSize)
            .Select(node => new OldFileRow(node, filter.Timestamp(node)!.Value)).ToArray();
        token.ThrowIfCancellationRequested();
        return new(generation, state, filter, rows, matches.Count, missing, page);
    }
}
