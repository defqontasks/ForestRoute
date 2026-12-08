using System.Globalization;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Exploration;

public enum FileTypeSort { Extension, TypeName, Count, LogicalSize, SizeOnDisk }

public sealed record FileTypeExample(string Path, long LogicalBytes, long? AllocatedBytes, bool IsHardLinkAlias)
{
    public string LogicalText => SizeText.Format(LogicalBytes);
    public string AllocatedText => IsHardLinkAlias ? "Counted at first name" :
        AllocatedBytes is { } bytes ? SizeText.Format(bytes) : "Unknown";
    public override string ToString() => Path;
}

public sealed record FileTypeRow(string Extension, string TypeName, long Count, long LogicalBytes,
    long AllocatedBytes, long UnknownSizes, IReadOnlyList<FileTypeExample> Examples)
{
    public string ExtensionText => Extension.Length == 0 ? "No extension" : Extension;
    public string CountText => Count.ToString("N0", CultureInfo.CurrentCulture);
    public string LogicalText => SizeText.Format(LogicalBytes);
    public string AllocatedText => SizeText.Format(AllocatedBytes) + (UnknownSizes > 0 ? " + ?" : "");
    public override string ToString() => $"{ExtensionText} - {TypeName}";
}

internal static class FileTypeNames
{
    public static string ExtensionFor(string path)
    {
        string name = Path.GetFileName(path);
        string extension = Path.GetExtension(name);
        // A lone leading dot (e.g. .gitignore) is a name, not a suffix.
        return extension.Length == name.Length ? "" : extension.ToLowerInvariant();
    }

    public static string Describe(string extension) => extension switch
    {
        "" => "File without extension",
        ".txt" => "Text document",
        ".md" => "Markdown document",
        ".pdf" => "PDF document",
        ".doc" or ".docx" => "Word document",
        ".xls" or ".xlsx" => "Excel spreadsheet",
        ".csv" or ".tsv" => "Delimited data",
        ".ppt" or ".pptx" => "PowerPoint presentation",
        ".jpg" or ".jpeg" => "JPEG image",
        ".png" => "PNG image",
        ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".svg" or ".ico" => "Image",
        ".mp3" or ".wav" or ".flac" or ".aac" or ".m4a" or ".ogg" => "Audio",
        ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".webm" => "Video",
        ".zip" or ".7z" or ".rar" or ".gz" or ".tar" => "Archive",
        ".exe" => "Application",
        ".dll" => "Application library",
        ".msi" or ".msix" => "Application package",
        ".iso" or ".vhd" or ".vhdx" => "Disk image",
        ".json" or ".xml" or ".yaml" or ".yml" => "Structured data",
        ".cs" or ".cpp" or ".h" or ".py" or ".js" or ".ts" or ".html" or ".css" => "Source code",
        ".log" => "Log file",
        ".tmp" => "Temporary file",
        ".bin" => "Binary file",
        _ => $"{extension[1..].ToUpperInvariant()} file",
    };
}

// Lives on the same worker as ExplorerTree. Use the scanner's contributions so bytes
// match Disk Usage even when hard-link names have different extensions. Counts include
// eligible file names; aliases contribute zero bytes. No filesystem reads are needed.
internal sealed class FileTypesIndex
{
    internal const int ExampleLimit = 20;

    private sealed class Bucket(string extension)
    {
        private readonly SortedDictionary<long, ScanNode> _files = [];
        private long _logical, _allocated, _unknown;
        private FileTypeRow? _cached;

        public int Count => _files.Count;
        public void Add(ScanNode node) { _files.Add(node.Id, node); Adjust(node, 1); }
        public void Remove(ScanNode node)
        {
            if (_files.Remove(node.Id)) Adjust(node, -1);
        }
        private void Adjust(ScanNode node, int sign)
        {
            _logical += sign * node.CountedLogicalSize;
            _allocated += sign * (node.AllocatedSize ?? 0);
            if (node.AllocatedSize is null) _unknown += sign;
            _cached = null;
        }
        public FileTypeRow Row() => _cached ??= new(extension, FileTypeNames.Describe(extension),
            Count, _logical, _allocated, _unknown, _files.Values.Take(ExampleLimit)
                .Select(node => new FileTypeExample(ExplorerPaths.Display(node.Path), node.LogicalSize,
                    node.AllocatedSize, node.Flags.HasFlag(NodeFlags.DuplicateHardLink))).ToArray());
    }

    private readonly Dictionary<string, Bucket> _types = new(StringComparer.Ordinal);
    private IReadOnlyList<FileTypeRow>? _cached;
    private (string Filter, FileTypeSort Sort, bool Descending) _query;
    public int Count => _types.Count;

    public void Clear() { _types.Clear(); _cached = null; }

    public void Update(ScanNode node, ScanNode? previous = null)
    {
        if (previous is not null && Eligible(previous))
        {
            string oldExtension = FileTypeNames.ExtensionFor(previous.Path);
            if (_types.TryGetValue(oldExtension, out Bucket? old))
            {
                old.Remove(previous);
                if (old.Count == 0) _types.Remove(oldExtension);
            }
            _cached = null;
        }
        if (!Eligible(node)) return;
        string extension = FileTypeNames.ExtensionFor(node.Path);
        if (!_types.TryGetValue(extension, out Bucket? bucket))
            _types.Add(extension, bucket = new(extension));
        bucket.Add(node);
        _cached = null;
    }

    private static bool Eligible(ScanNode node) => !node.IsDirectory && node.SkipReason == SkipReason.None;

    public IReadOnlyList<FileTypeRow> Query(string filter = "", FileTypeSort sort = FileTypeSort.LogicalSize,
        bool descending = true)
    {
        var query = (filter.Trim(), sort, descending);
        if (_cached is not null && _query == query) return _cached;
        IEnumerable<FileTypeRow> rows = _types.Values.Select(bucket => bucket.Row()).Where(row =>
            row.ExtensionText.Contains(query.Item1, StringComparison.OrdinalIgnoreCase) ||
            row.TypeName.Contains(query.Item1, StringComparison.OrdinalIgnoreCase));
        IOrderedEnumerable<FileTypeRow> ordered = sort switch
        {
            FileTypeSort.Extension => Order(rows, row => row.ExtensionText, descending, StringComparer.OrdinalIgnoreCase),
            FileTypeSort.TypeName => Order(rows, row => row.TypeName, descending, StringComparer.OrdinalIgnoreCase),
            FileTypeSort.Count => Order(rows, row => row.Count, descending),
            FileTypeSort.SizeOnDisk => Order(rows, row => row.AllocatedBytes, descending),
            _ => Order(rows, row => row.LogicalBytes, descending),
        };
        _query = query;
        return _cached = ordered.ThenBy(row => row.Extension, StringComparer.Ordinal).ToArray();
    }

    private static IOrderedEnumerable<FileTypeRow> Order<T>(IEnumerable<FileTypeRow> rows,
        Func<FileTypeRow, T> key, bool descending, IComparer<T>? comparer = null) => descending
        ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer);
}
