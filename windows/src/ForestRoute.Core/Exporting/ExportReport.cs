using System.Globalization;
using System.Reflection;
using ForestRoute.Core.Comparison;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Exporting;

public enum ExportFormat { Csv, Json, Html, Pdf }
public enum ExportView { DiskUsage, LargestFiles, FileTypes }

/// <summary>A point-in-time report. Row values are strings, numbers or null (unknown).
/// Columns describe the corresponding values in every row; byte values are exact.</summary>
public sealed record ExportReport(string Title, IReadOnlyDictionary<string, object?> Metadata,
    string Notes, IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows)
{
    public int SchemaVersion => 1;
}

internal sealed record ScanReportEntry(ScanNode Node, long LogicalBytes, long AllocatedBytes, long UnknownSizes);
internal sealed record ScanReportSource(string Root, ExplorerState State, ScanSnapshot Totals,
    IReadOnlyList<ScanReportEntry> Entries, IReadOnlyList<LargestFileRow> LargestFiles, int LargestFilesLimit,
    IReadOnlyList<FileTypeRow> FileTypes, string FileTypesFilter, int TotalFileTypes);

public static class ExportReports
{
    private static Dictionary<string, object?> Metadata(string root, DateTimeOffset capturedAt) => new()
    {
        ["Application"] = AppIdentity.Name,
        ["Version"] = typeof(AppIdentity).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
        ["Scan root"] = ExplorerPaths.Display(root),
        ["Captured at UTC"] = capturedAt,
    };

    internal static ExportReport Scan(ScanReportSource source, ExportView view, DateTimeOffset startedAt,
        DateTimeOffset? completedAt, ScanOptions options, CancellationToken token = default)
    {
        var metadata = Metadata(source.Root, DateTimeOffset.UtcNow);
        metadata["Scan started UTC"] = startedAt;
        metadata["Scan ended UTC"] = completedAt;
        metadata["Scan state"] = source.State.ToString();
        metadata["Coverage"] = source.State != ExplorerState.Completed || source.Totals.Errors > 0 || source.Totals.UnknownSizes > 0
            ? "Partial / incomplete totals" : "Completed within scan policy";
        metadata["Skip system directories"] = options.SkipSystemDirectories;
        metadata["Exclusions"] = string.Join("; ", options.Exclusions);
        metadata["Files"] = source.Totals.Files;
        metadata["Directories (including root)"] = source.Totals.Directories;
        metadata["Logical bytes"] = source.Totals.LogicalBytes;
        metadata["Named logical bytes"] = source.Totals.NamedLogicalBytes;
        metadata["Known allocated bytes"] = source.Totals.AllocatedBytes;
        metadata["Duplicate hard links"] = source.Totals.DuplicateHardLinks;
        metadata["Errors"] = source.Totals.Errors;
        metadata["Unknown sizes"] = source.Totals.UnknownSizes;
        metadata["Unknown identities"] = source.Totals.UnknownIdentities;
        string notes = "Totals cover the whole scan, within its exclusions. Hard-linked bytes count once; unknown identities can prevent deduplication. " +
            "Allocated totals contain known bytes only. Null/Unknown is not zero. Directory metadata and filesystem overhead are excluded. ";
        List<object?[]> rows = [];
        string title;
        string[] columns;
        switch (view)
        {
            case ExportView.DiskUsage:
                title = "Disk Usage";
                metadata["Scope"] = "Entire scan, including root; independent of search, navigation and paging";
                notes += "Folder rows include descendants; do not sum parent and child rows. Named file length includes hard-link aliases; logical bytes use counted contributions.";
                columns = ["Path", "Kind", "Logical bytes", "Known allocated bytes", "Unknown sizes", "Named file length", "Modified UTC", "Flags", "Skip reason", "Error"];
                foreach (var entry in source.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    var node = entry.Node;
                    rows.Add([ExplorerPaths.Display(node.Path), node.IsDirectory ? "Folder" : "File", entry.LogicalBytes,
                        node.IsDirectory ? entry.AllocatedBytes : node.AllocatedSize, entry.UnknownSizes,
                        node.IsDirectory || node.Error is not null || node.SkipReason != SkipReason.None ? null : node.LogicalSize,
                        node.LastModifiedUtc, node.Flags.ToString(), node.SkipReason.ToString(), node.Error?.Message]);
                }
                break;
            case ExportView.LargestFiles:
                title = "Largest Files";
                metadata["Scope"] = $"Top {source.LargestFilesLimit} files, ranked by logical bytes; identities appear once";
                columns = ["Path", "Logical bytes", "Allocated bytes", "Extension", "Modified UTC"];
                foreach (var row in source.LargestFiles)
                {
                    token.ThrowIfCancellationRequested();
                    rows.Add([row.Path, row.LogicalBytes, row.AllocatedBytes, row.TypeText, row.LastModifiedUtc]);
                }
                break;
            case ExportView.FileTypes:
                title = "File Types";
                metadata["Scope"] = "All matching types in the current sort order";
                metadata["Type filter"] = source.FileTypesFilter;
                metadata["Total types (unfiltered)"] = source.TotalFileTypes;
                notes += "Counts include file names. Hard-linked bytes belong to the first scanned name's extension.";
                columns = ["Extension", "Type", "Files", "Logical bytes", "Known allocated bytes", "Unknown sizes"];
                foreach (var row in source.FileTypes)
                {
                    token.ThrowIfCancellationRequested();
                    rows.Add([row.ExtensionText, row.TypeName, row.Count, row.LogicalBytes, row.AllocatedBytes, row.UnknownSizes]);
                }
                break;
            default: throw new ArgumentOutOfRangeException(nameof(view));
        }
        metadata["Exported rows"] = rows.Count;
        return new(title, metadata, notes, columns, rows.AsReadOnly());
    }

    public static ExportReport Compare(SavedScanSnapshot before, SavedScanSnapshot after,
        ScanComparisonResult result, ScanChangeKind? filter = null, CancellationToken token = default)
    {
        var metadata = Metadata(after.Root, DateTimeOffset.UtcNow);
        metadata["Before snapshot UTC"] = before.CapturedAtUtc;
        metadata["After snapshot UTC"] = after.CapturedAtUtc;
        metadata["Scope"] = filter?.ToString() ?? "All changes";
        metadata["Before logical bytes (all names)"] = result.BeforeBytes;
        metadata["After logical bytes (all names)"] = result.AfterBytes;
        metadata["Before files"] = before.Entries.Count(e => !e.IsDirectory);
        metadata["After files"] = after.Entries.Count(e => !e.IsDirectory);
        metadata["Before directories (including root)"] = before.Entries.Count(e => e.IsDirectory);
        metadata["After directories (including root)"] = after.Entries.Count(e => e.IsDirectory);
        metadata["Added"] = result.Added;
        metadata["Removed"] = result.Removed;
        metadata["Grown"] = result.Grown;
        metadata["Uncertain entries"] = result.UncertainEntries;
        metadata["Coverage"] = result.UncertainEntries > 0 ? "Incomplete comparison" : "Completed within scan policy";
        metadata["Skip system directories"] = after.SkipSystemDirectories;
        metadata["Exclusions"] = string.Join("; ", after.Exclusions);
        List<object?[]> rows = [];
        foreach (var row in result.Changes)
        {
            token.ThrowIfCancellationRequested();
            if (filter is null || row.Kind == filter)
                rows.Add([Path.Combine(ExplorerPaths.Display(after.Root), row.RelativePath), row.TypeText,
                    row.ChangeText, row.BeforeBytes, row.AfterBytes, row.DeltaBytes]);
        }
        metadata["Exported rows"] = rows.Count;
        return new("Compare scans", metadata,
            "All matching changes are exported, across every page. Before/after direction matches the selected slots. " +
            "Sizes count all file names, including hard links. Folders include descendants: do not sum rows. " +
            "Unchanged and shrinking entries are omitted. Unknown coverage does not imply removal or growth.",
            ["Path", "Kind", "Change", "Before bytes", "After bytes", "Difference bytes"], rows.AsReadOnly());
    }

    internal static string Text(object? value) => value switch
    {
        null => "Unknown",
        DateTimeOffset date => date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}
