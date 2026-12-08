namespace ForestRoute.Core.Exploration;

/// <summary>A directory's existing scanner totals, or a file's deduplicated contribution.</summary>
public sealed record VisualMapEntry(long Id, string Name, string Path, bool IsDirectory,
    long Bytes, long UnknownSizes = 0);

public sealed record VisualMapNode(VisualMapEntry Entry, IReadOnlyList<VisualMapNode> Children,
    int AggregatedItems = 0)
{
    public bool IsAggregate => AggregatedItems > 0;
}

public sealed record VisualMapSnapshot(long Generation, bool ShowAllocated, VisualMapNode Root);

/// <summary>
/// Bounded, window-independent projection. Reads children only for expanded map folders;
/// never copies the whole scan. The heap retains at most 32 candidates even for 100k siblings.
/// Zero-byte entries have no area; a group reveals its containing directory.
/// </summary>
public static class VisualMapBuilder
{
    public const int MaximumNodes = 256;
    public const int MaximumChildren = 32;
    public const int MaximumDepth = 3;
    public const double MinimumRootFraction = 0.002;

    private sealed class Branch(VisualMapNode node, int depth)
    {
        public VisualMapNode Node = node;
        public int Depth = depth;
        public List<Branch> Children = [];
        public VisualMapNode Freeze() => Node with { Children = Children.Select(child => child.Freeze()).ToArray() };
    }

    public static VisualMapNode Build(VisualMapEntry root, Func<long, IEnumerable<VisualMapEntry>> children,
        int maxDepth = MaximumDepth)
    {
        ArgumentNullException.ThrowIfNull(children);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDepth, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxDepth, MaximumDepth);
        var top = new Branch(new(root, []), 0);
        var pending = new PriorityQueue<Branch, (long Bytes, long Id)>();
        pending.Enqueue(top, (-Math.Max(0, root.Bytes), root.Id));
        int count = 1;
        while (pending.TryDequeue(out Branch? branch, out _))
        {
            if (!branch.Node.Entry.IsDirectory || branch.Node.IsAggregate || branch.Depth >= maxDepth ||
                branch.Node.Entry.Bytes <= 0 || MaximumNodes - count < 2) continue;
            var selected = Aggregate(branch.Node.Entry, children(branch.Node.Entry.Id),
                Math.Min(MaximumChildren, MaximumNodes - count), root.Bytes * MinimumRootFraction);
            foreach (VisualMapNode node in selected)
            {
                var child = new Branch(node, branch.Depth + 1);
                branch.Children.Add(child);
                pending.Enqueue(child, (-node.Entry.Bytes, node.Entry.Id));
            }
            count += selected.Count;
        }
        return top.Freeze();
    }

    public static IReadOnlyList<VisualMapNode> Aggregate(VisualMapEntry parent,
        IEnumerable<VisualMapEntry> children, int limit = MaximumChildren, double minimumBytes = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaximumChildren);
        if (!double.IsFinite(minimumBytes) || minimumBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(minimumBytes));

        // Lowest weight (then highest ID) is evicted first, so ties are deterministic.
        var largest = new PriorityQueue<VisualMapEntry, (long Bytes, long ReverseId)>();
        long total = 0, unknown = 0;
        int positiveCount = 0;
        foreach (VisualMapEntry entry in children)
        {
            if (entry.Bytes <= 0) continue;
            total = checked(total + entry.Bytes);
            unknown = checked(unknown + entry.UnknownSizes);
            positiveCount++;
            if (entry.Bytes < minimumBytes) continue;
            largest.Enqueue(entry, (entry.Bytes, -entry.Id));
            if (largest.Count > limit) largest.Dequeue();
        }
        // Reserve one slot for the sum of every omitted positive child.
        if (positiveCount > largest.Count && largest.Count == limit) largest.Dequeue();
        var entries = largest.UnorderedItems.Select(item => item.Element)
            .OrderByDescending(entry => entry.Bytes).ThenBy(entry => entry.Id).ToArray();
        List<VisualMapNode> result = entries.Select(entry => new VisualMapNode(entry, [])).ToList();
        int omitted = positiveCount - entries.Length;
        if (omitted > 0)
            result.Add(new(parent with
            {
                Name = $"Other items ({omitted:N0})",
                Bytes = total - entries.Sum(entry => entry.Bytes),
                UnknownSizes = unknown - entries.Sum(entry => entry.UnknownSizes),
            }, [], omitted));
        return result.OrderByDescending(node => node.Entry.Bytes).ThenBy(node => node.Entry.Id).ToArray();
    }
}
