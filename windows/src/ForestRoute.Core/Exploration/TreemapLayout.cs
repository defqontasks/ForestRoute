namespace ForestRoute.Core.Exploration;

public readonly record struct MapRect(double X, double Y, double Width, double Height)
{
    public double Area => Width * Height;
}

public sealed record TreemapCell(VisualMapNode Node, MapRect Bounds, MapRect HitBounds, int Depth,
    bool HasVisibleChildren);

/// <summary>Squarified treemap geometry in device-independent pixels; no UI dependencies.</summary>
public static class TreemapLayout
{
    public static IReadOnlyList<TreemapCell> Create(VisualMapNode root, double width, double height)
    {
        if (!ValidSize(width, height) || root.Entry.Bytes <= 0) return [];
        List<TreemapCell> cells = [];
        var bounds = new MapRect(0, 0, width, height);
        if (root.Children.Count == 0) Add(root, bounds, 0);
        else AddChildren(root.Children, bounds, 0);
        return cells;

        void AddChildren(IReadOnlyList<VisualMapNode> children, MapRect area, int depth)
        {
            var rectangles = Partition(children.Select(child => child.Entry.Bytes).ToArray(), area);
            for (int i = 0; i < children.Count; i++)
                if (rectangles[i].Area > 0) Add(children[i], rectangles[i], depth);
        }

        void Add(VisualMapNode node, MapRect area, int depth)
        {
            bool expand = node.Children.Count > 0 && area.Width >= 96 && area.Height >= 76;
            // Parent headers and child cells have disjoint hit regions.
            var hit = expand ? area with { Height = 24 } : area;
            cells.Add(new(node, area, hit, depth, expand));
            if (expand)
                AddChildren(node.Children, new(area.X + 3, area.Y + 26, area.Width - 6, area.Height - 29), depth + 1);
        }
    }

    public static IReadOnlyList<MapRect> Partition(IReadOnlyList<long> weights, MapRect bounds)
    {
        var result = new MapRect[weights.Count];
        if (!ValidSize(bounds.Width, bounds.Height) || !double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y))
            return result;
        var ordered = weights.Select((weight, index) => (Weight: weight, Index: index))
            .Where(item => item.Weight > 0).OrderByDescending(item => item.Weight).ThenBy(item => item.Index).ToArray();
        double total = ordered.Sum(item => (double)item.Weight);
        if (total <= 0) return result;
        var areas = ordered.Select(item => item.Weight / total * bounds.Area).ToArray();
        int start = 0;
        while (start < areas.Length && bounds.Width > 0 && bounds.Height > 0)
        {
            double side = Math.Min(bounds.Width, bounds.Height), sum = areas[start];
            int end = start + 1;
            while (end < areas.Length && Worst(sum + areas[end], areas[start], areas[end], side) <=
                   Worst(sum, areas[start], areas[end - 1], side))
                sum += areas[end++];
            bool vertical = bounds.Width >= bounds.Height;
            double extent = vertical ? bounds.Height : bounds.Width;
            double thickness = Math.Min(vertical ? bounds.Width : bounds.Height, sum / extent);
            double offset = 0;
            for (int i = start; i < end; i++)
            {
                double length = i == end - 1 ? extent - offset : Math.Min(extent - offset, areas[i] / thickness);
                result[ordered[i].Index] = vertical
                    ? new(bounds.X, bounds.Y + offset, thickness, length)
                    : new(bounds.X + offset, bounds.Y, length, thickness);
                offset += length;
            }
            bounds = vertical ? new(bounds.X + thickness, bounds.Y, Math.Max(0, bounds.Width - thickness), bounds.Height)
                : new(bounds.X, bounds.Y + thickness, bounds.Width, Math.Max(0, bounds.Height - thickness));
            start = end;
        }
        return result;
    }

    private static double Worst(double sum, double largest, double smallest, double side) =>
        Math.Max(side * side * largest / (sum * sum), sum * sum / (side * side * smallest));

    private static bool ValidSize(double width, double height) =>
        double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0 &&
        double.IsFinite(width * height);
}
