using ForestRoute.Core.Scanning;
using ForestRoute.Core.Duplicates;
using ForestRoute.Core.Exporting;

namespace ForestRoute.Core.Exploration;

// Owned by ExplorerController's background workers; never read by XAML.
internal sealed class ExplorerTree(DeleteRiskClassifier? riskClassifier = null)
{
    private readonly DeleteRiskClassifier _riskClassifier = riskClassifier ?? new();
    private sealed class Entry(ScanNode node)
    {
        public ScanNode Node = node;
        public readonly List<long> Children = [];
        public long Logical, Allocated, Files, Folders, Errors, Unknown;
    }

    internal const int PageSize = 500;
    private readonly Dictionary<long, Entry> _nodes = [];
    private readonly LargestFilesIndex _largestFiles = new();
    private readonly FileTypesIndex _fileTypes = new();
    private string _fileTypesFilter = "";
    private FileTypeSort _fileTypesSort = FileTypeSort.LogicalSize;
    private bool _fileTypesDescending = true;
    private int _largestFilesLimit = LargestFilesIndex.DefaultLimit;
    private long? _revealId;
    private readonly HashSet<long> _expanded = [];
    private long? _rootId, _currentId;
    private string _root = "", _search = "";
    private int _page;
    private ScanSnapshot? _totals;
    private ExplorerState _state;
    private string? _error;
    private bool _cancelling;
    private bool _showAllocated, _sizeDescending = true;
    private readonly Dictionary<long, string> _permissionSkipped = [];
    private long _mapRevision, _cachedMapRevision = -1;
    private bool _cachedMapAllocated;
    private int _cachedMapDepth;
    private VisualMapNode? _cachedMap;

    public void Reset(string root)
    {
        _nodes.Clear(); _expanded.Clear();
        _largestFiles.Clear(); _revealId = null;
        _fileTypes.Clear();
        _permissionSkipped.Clear();
        _rootId = _currentId = null;
        _root = ExplorerPaths.Display(root); _search = ""; _page = 0;
        _totals = null; _error = null; _cancelling = false;
        _state = ExplorerState.Scanning;
        _mapRevision++;
        _cachedMap = null;
    }

    public void Apply(ScanUpdate update)
    {
        _totals = update.Snapshot;
        if (update.Error is { } error) _error = $"{ExplorerPaths.Display(error.Path)}: {error.Message}";
        if (update.Node is { } node)
        {
            _mapRevision++;
            _largestFiles.Update(node, _nodes.TryGetValue(node.Id, out Entry? previous) ? previous.Node : null);
            _fileTypes.Update(node, previous?.Node);
            if (!_nodes.TryGetValue(node.Id, out Entry? entry))
            {
                entry = new Entry(node);
                _nodes.Add(node.Id, entry);
                if (node.ParentId is { } parent) _nodes[parent].Children.Add(node.Id);
                else { _rootId = _currentId = node.Id; _expanded.Add(node.Id); }
                // Use Core's identity-deduplicated contribution, never recalculate disk use.
                AddToAncestors(node.Id, node.CountedLogicalSize, node.AllocatedSize ?? 0,
                    node.IsDirectory ? 0 : 1, node.IsDirectory ? 1 : 0,
                    node.Flags.HasFlag(NodeFlags.SizeUnknown) ? 1 : 0, 0);
            }
            entry.Node = node;
            if (node.IsDirectory && node.SkipReason == SkipReason.Unreadable && node.Error?.IsPermissionDenied == true)
                _permissionSkipped.TryAdd(node.Id, ExplorerPaths.Display(node.Path));
            if (update.Kind == ScanUpdateKind.Error) AddToAncestors(node.Id, 0, 0, 0, 0, 0, 1);
        }
        if (update.Kind == ScanUpdateKind.Completed)
        {
            _state = update.Snapshot.State switch
            {
                ScanState.Cancelled => ExplorerState.Cancelled,
                ScanState.Failed => ExplorerState.Failed,
                _ => ExplorerState.Completed,
            };
            // Core reports an unreadable root as completed-with-errors. It cannot be browsed.
            if (_state == ExplorerState.Completed && _rootId is { } id &&
                _nodes[id].Node.SkipReason == SkipReason.Unreadable)
                _state = ExplorerState.Failed;
        }
    }

    private void AddToAncestors(long id, long logical, long allocated, long files, long folders, long unknown, long errors)
    {
        long? current = id;
        while (current is { } key)
        {
            Entry entry = _nodes[key];
            entry.Logical += logical; entry.Allocated += allocated;
            entry.Files += files; entry.Folders += folders; entry.Unknown += unknown; entry.Errors += errors;
            current = entry.Node.ParentId;
        }
    }

    public void Fail(string message) { _state = ExplorerState.Failed; _error = message; }
    public ScanReportSource? ReportSource(ExportView view) => _rootId is null || _totals is null ? null :
        new(_root, _state, _totals,
            view == ExportView.DiskUsage ? _nodes.Values.Select(entry =>
                new ScanReportEntry(entry.Node, entry.Logical, entry.Allocated, entry.Unknown)).ToArray() : [],
            view == ExportView.LargestFiles ? _largestFiles.Top(_largestFilesLimit) : [], _largestFilesLimit,
            view == ExportView.FileTypes ? _fileTypes.Query(_fileTypesFilter, _fileTypesSort, _fileTypesDescending) : [],
            _fileTypesFilter, _fileTypes.Count);
    public DuplicateScanSnapshot? DuplicateSnapshot(long generation) => _rootId is null ? null :
        new(generation, _root, _state, _nodes.Values.Select(entry => entry.Node).ToArray());
    public (ExplorerState State, ScanNode[] Nodes) OldFilesSource() =>
        (_state, _nodes.Values.Select(entry => entry.Node).ToArray());
    public void Cancelling() => _cancelling = true;
    public void Search(string value) { _search = value.Trim(); _page = 0; }
    public void Page(int delta) => _page = Math.Max(0, _page + Math.Sign(delta));
    public void SetSizeDisplay(bool allocated) { _showAllocated = allocated; _page = 0; }
    public void SortSize(bool descending) { _sizeDescending = descending; _page = 0; }
    public void SetLargestFilesLimit(int limit) => _largestFilesLimit = Math.Clamp(limit, 1, LargestFilesIndex.MaximumLimit);
    public void SetFileTypesView(string filter, FileTypeSort sort, bool descending)
    { _fileTypesFilter = filter.Trim(); _fileTypesSort = sort; _fileTypesDescending = descending; }

    public bool RevealFile(long id)
    {
        if (!_nodes.TryGetValue(id, out Entry? entry) || entry.Node.IsDirectory ||
            entry.Node.ParentId is not { } parent) return false;
        Navigate(parent);
        // Find the exact page in the existing tree order, including expanded siblings.
        int index = 0;
        foreach (var item in Visible())
        {
            if (item.Id == id) { _page = index / PageSize; _revealId = id; return true; }
            index++;
        }
        return false;
    }

    public bool RevealNode(long id)
    {
        if (!_nodes.TryGetValue(id, out Entry? entry)) return false;
        if (!entry.Node.IsDirectory) return RevealFile(id);
        Navigate(id);
        _revealId = id;
        return true;
    }

    public VisualMapNode? VisualMap(bool allocated, int depth, long? rootId = null)
    {
        if ((rootId ?? _rootId) is not { } root || !_nodes.ContainsKey(root)) return null;
        if (_cachedMap is not null && _cachedMapRevision == _mapRevision &&
            _cachedMapAllocated == allocated && _cachedMapDepth == depth && _cachedMap.Entry.Id == root) return _cachedMap;
        VisualMapEntry MapEntry(Entry entry) => new(entry.Node.Id,
            string.IsNullOrEmpty(entry.Node.Name) ? ExplorerPaths.Display(entry.Node.Path) : entry.Node.Name,
            ExplorerPaths.Display(entry.Node.Path), entry.Node.IsDirectory,
            allocated ? entry.Allocated : entry.Logical, entry.Unknown);
        _cachedMap = VisualMapBuilder.Build(MapEntry(_nodes[root]),
            id => _nodes[id].Children.Select(child => MapEntry(_nodes[child])), depth);
        _cachedMapRevision = _mapRevision;
        _cachedMapAllocated = allocated;
        _cachedMapDepth = depth;
        return _cachedMap;
    }
    public void Navigate(long id)
    {
        if (!_nodes.TryGetValue(id, out Entry? entry) || !entry.Node.IsDirectory) return;
        _currentId = id; _expanded.Add(id); _search = ""; _page = 0;
    }
    public void Toggle(long id)
    {
        if (!_nodes.TryGetValue(id, out Entry? entry) || !entry.Node.IsDirectory) return;
        if (!_expanded.Add(id)) _expanded.Remove(id);
    }

    public ExplorerFrame Frame()
    {
        List<ExplorerBreadcrumb> breadcrumbs = [];
        for (long? key = _currentId; key is { } id; key = _nodes[id].Node.ParentId)
        {
            ScanNode node = _nodes[id].Node;
            string path = ExplorerPaths.Display(node.Path);
            breadcrumbs.Add(new(id, node.ParentId is null ? path : node.Name, path));
        }
        breadcrumbs.Reverse();

        // Only a bounded page is materialized. Searching and walking expanded branches happen
        // off the dispatcher. All results remain accessible via paging and folder navigation.
        List<(long Id, int Depth)> page = [];
        int count = 0, offset = _page * PageSize;
        foreach (var item in Visible())
        {
            if (count >= offset && page.Count < PageSize) page.Add(item);
            count++;
        }
        if (_page > 0 && offset >= count)
        {
            _page = Math.Max(0, (count - 1) / PageSize);
            return Frame();
        }
        ExplorerRow[] rows = page.Select(item =>
        {
            Entry entry = _nodes[item.Id];
            ScanNode node = entry.Node;
            string detail = node.Error?.Message ?? (node.SkipReason != SkipReason.None
                ? $"Not traversed: {node.SkipReason}" : node.Flags.HasFlag(NodeFlags.DuplicateHardLink)
                ? "Hard link — bytes counted at the first name" : node.Flags.HasFlag(NodeFlags.OnlineOnly)
                ? "Online-only" : node.Flags.HasFlag(NodeFlags.Partial) ? "Partly available locally" : "");
            return new ExplorerRow(node.Id, string.IsNullOrEmpty(node.Name) ? ExplorerPaths.Display(node.Path) : node.Name,
                ExplorerPaths.Display(node.Path), node.IsDirectory, item.Depth, _expanded.Contains(node.Id),
                entry.Logical, entry.Allocated, entry.Files, entry.Folders - (node.IsDirectory ? 1 : 0),
                entry.Errors, entry.Unknown, detail)
            {
                DeleteRisk = _riskClassifier.Classify(node.Path),
                LastModifiedUtc = node.LastModifiedUtc,
                ShowAllocated = _showAllocated,
                PercentOfParent = Percentage(entry),
            };
        }).ToArray();
        long? revealId = _revealId;
        _revealId = null;
        return new(_state, _root, breadcrumbs.LastOrDefault()?.Path ?? _root, _search, _totals,
            rows, breadcrumbs, _page, count, PageSize, _error, _cancelling)
        {
            ShowAllocated = _showAllocated, SizeDescending = _sizeDescending,
            LargestFiles = _largestFiles.Top(_largestFilesLimit), LargestFilesLimit = _largestFilesLimit,
            FileTypes = _fileTypes.Query(_fileTypesFilter, _fileTypesSort, _fileTypesDescending),
            TotalFileTypes = _fileTypes.Count, FileTypesFilter = _fileTypesFilter,
            RevealFileId = revealId,
            PermissionSkippedFolders = _permissionSkipped.Count,
            PermissionSkippedPaths = _permissionSkipped.Values.Take(100).ToArray(),
        };
    }

    private long Size(Entry entry) => _showAllocated ? entry.Allocated : entry.Logical;
    private double Percentage(Entry entry)
    {
        Entry parent = entry.Node.ParentId is { } id ? _nodes[id] : entry;
        return Size(parent) > 0 ? Math.Clamp(100.0 * Size(entry) / Size(parent), 0, 100) : 0;
    }
    private IOrderedEnumerable<Entry> Sorted(IEnumerable<Entry> entries) =>
        (_sizeDescending ? entries.OrderByDescending(Size) : entries.OrderBy(Size)).ThenBy(e => e.Node.Id);

    private IEnumerable<(long Id, int Depth)> Visible()
    {
        if (_search.Length > 0)
        {
            // Search the entire scan, including collapsed folders and outside the current view.
            foreach (Entry entry in Sorted(_nodes.Values.Where(e => ExplorerPaths.MatchesName(e.Node.Name, _search))))
                yield return (entry.Node.Id, 0);
            yield break;
        }
        if (_currentId is not { } current) yield break;
        Stack<(long Id, int Depth)> pending = new();
        pending.Push((current, 0));
        while (pending.TryPop(out var item))
        {
            yield return item;
            if (!_expanded.Contains(item.Id)) continue;
            var children = Sorted(_nodes[item.Id].Children.Select(id => _nodes[id])).ToArray();
            for (int i = children.Length - 1; i >= 0; i--) pending.Push((children[i].Node.Id, item.Depth + 1));
        }
    }
}
