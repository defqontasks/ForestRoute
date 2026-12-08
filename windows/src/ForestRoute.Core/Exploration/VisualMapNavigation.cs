namespace ForestRoute.Core.Exploration;

/// <summary>Map-only navigation; never changes Explorer selection, search or scan totals.</summary>
public sealed class VisualMapNavigation
{
    private readonly List<VisualMapEntry> _trail = [];
    private long? _generation;
    public IReadOnlyList<VisualMapEntry> Breadcrumbs => _trail.AsReadOnly();
    public long? RootId => _trail.Count == 0 ? null : _trail[^1].Id;
    public bool CanGoBack => _trail.Count > 1;

    public void Reset() { _generation = null; _trail.Clear(); }

    public void Apply(VisualMapSnapshot snapshot)
    {
        if (_generation != snapshot.Generation || RootId != snapshot.Root.Entry.Id) _trail.Clear();
        _generation = snapshot.Generation;
        if (_trail.Count == 0) _trail.Add(snapshot.Root.Entry);
        else _trail[^1] = snapshot.Root.Entry;
    }

    public bool Zoom(VisualMapSnapshot snapshot, VisualMapNode target)
    {
        if (_generation != snapshot.Generation || RootId != snapshot.Root.Entry.Id ||
            target.IsAggregate || target.Entry.Id == RootId) return false;
        List<VisualMapEntry> path = [];
        if (!Find(snapshot.Root)) return false;
        _trail.AddRange(path);
        return true;

        bool Find(VisualMapNode parent)
        {
            foreach (var child in parent.Children.Where(child => !child.IsAggregate))
            {
                path.Add(child.Entry);
                if (ReferenceEquals(child, target) || Find(child)) return true;
                path.RemoveAt(path.Count - 1);
            }
            return false;
        }
    }

    public bool Back() => GoTo(_trail.Count - 2);

    public bool GoTo(int index)
    {
        if (index < 0 || index >= _trail.Count - 1) return false;
        _trail.RemoveRange(index + 1, _trail.Count - index - 1);
        return true;
    }
}
