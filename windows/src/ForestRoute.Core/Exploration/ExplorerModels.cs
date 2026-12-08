using System.Globalization;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Exploration;

public enum ExplorerState { Empty, Scanning, Completed, Cancelled, Failed }

public sealed record ExplorerBreadcrumb(long Id, string Name, string Path)
{
    public override string ToString() => Name;
}

public sealed record ExplorerRow(long Id, string Name, string Path, bool IsDirectory,
    int Depth, bool IsExpanded, long LogicalBytes, long AllocatedBytes, long Files,
    long Folders, long Errors, long UnknownSizes, string Detail)
{
    public DeleteRiskWarning DeleteRisk { get; init; } = DeleteRiskWarning.None;
    public DateTimeOffset? LastModifiedUtc { get; init; }
    public double PercentOfParent { get; init; }
    public bool ShowAllocated { get; init; }
    public string SizeDisplayText => ShowAllocated ? AllocatedText : LogicalText;
    public string ItemsText => (Files + Folders).ToString("N0", CultureInfo.CurrentCulture);
    public string PercentText => $"{PercentOfParent:0.##}%";
    public string LastModifiedText => LastModifiedUtc?.ToLocalTime().ToString("dd MMM yyyy HH:mm", CultureInfo.CurrentCulture) ?? "—";
    public string LogicalText => SizeText.Format(LogicalBytes);
    public string AllocatedText => SizeText.Format(AllocatedBytes) + (UnknownSizes > 0 ? " + ?" : "");
    public string FilesText => Files.ToString("N0", CultureInfo.CurrentCulture);
    public string FoldersText => Folders.ToString("N0", CultureInfo.CurrentCulture);
    public string ErrorText => Errors == 0 ? "" : $"⚠ {Errors:N0}";
}

public sealed record ExplorerFrame(ExplorerState State, string Root, string CurrentPath,
    string Search, ScanSnapshot? Totals, IReadOnlyList<ExplorerRow> Rows,
    IReadOnlyList<ExplorerBreadcrumb> Breadcrumbs, int Page, int TotalRows, int PageSize,
    string? Error, bool CancellationRequested)
{
    public long Generation { get; init; }
    public IReadOnlyList<LargestFileRow> LargestFiles { get; init; } = [];
    public int LargestFilesLimit { get; init; } = 100;
    public IReadOnlyList<FileTypeRow> FileTypes { get; init; } = [];
    public int TotalFileTypes { get; init; }
    public string FileTypesFilter { get; init; } = "";
    public long? RevealFileId { get; init; }
    public bool ShowAllocated { get; init; }
    public bool SizeDescending { get; init; } = true;
    public int PermissionSkippedFolders { get; init; }
    public IReadOnlyList<string> PermissionSkippedPaths { get; init; } = [];
    public bool IsScanning => State == ExplorerState.Scanning;
    public bool IsPartial => State is ExplorerState.Cancelled or ExplorerState.Failed;
    public bool HasPrevious => Page > 0;
    public bool HasNext => (long)(Page + 1) * PageSize < TotalRows;
    public string PageText => TotalRows == 0 ? "0 results" :
        $"{Page * PageSize + 1:N0}–{Math.Min((Page + 1) * PageSize, TotalRows):N0} of {TotalRows:N0}";
    public string StateText => State switch
    {
        ExplorerState.Empty => "Choose a folder or drive to start",
        ExplorerState.Scanning when CancellationRequested => "Cancelling… Partial results remain available",
        ExplorerState.Scanning => "Scanning… Totals are still growing",
        ExplorerState.Cancelled => "Cancelled — partial results",
        ExplorerState.Failed => "Failed — partial results",
        _ when Totals?.Errors > 0 => "Completed with scan errors — totals may be incomplete",
        _ => "Completed",
    };
}

public static class SizeText
{
    public static string Format(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return $"{size.ToString(unit == 0 ? "N0" : "N1", CultureInfo.CurrentCulture)} {units[unit]}";
    }
}

public static class ExplorerPaths
{
    public static string Display(string path) => path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
        ? @"\\" + path[8..] : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;

    public static bool MatchesName(string name, string search) =>
        name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);
}
