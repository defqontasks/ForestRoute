namespace ForestRoute.Core.Exploration;

/// <summary>Angles are radians, clockwise from twelve o'clock; depth zero is the first ring.</summary>
public sealed record SunburstSegment(VisualMapNode Node, double CenterX, double CenterY,
    double InnerRadius, double OuterRadius, double StartAngle, double SweepAngle, int Depth);

/// <summary>Byte-weighted hierarchical rings over the same bounded projection as the treemap.</summary>
public static class SunburstLayout
{
    public static IReadOnlyList<SunburstSegment> Create(VisualMapNode root, double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 ||
            root.Entry.Bytes <= 0) return [];
        double radius = Math.Min(width, height) / 2;
        double hole = radius * 0.22;
        int levels = Math.Max(1, Levels(root));
        double ring = (radius - hole) / levels;
        List<SunburstSegment> segments = [];
        if (root.Children.Any(child => child.Entry.Bytes > 0)) AddChildren(root, 0, Math.Tau, 0);
        else Add(root, 0, Math.Tau, 0);
        return segments;

        void AddChildren(VisualMapNode parent, double start, double sweep, int depth)
        {
            var children = parent.Children.Where(child => child.Entry.Bytes > 0).ToArray();
            double total = children.Sum(child => (double)child.Entry.Bytes);
            double end = start + sweep, cursor = start;
            for (int i = 0; i < children.Length; i++)
            {
                // Close the final segment exactly, without gaps from cumulative rounding.
                double next = i == children.Length - 1 ? end
                    : Math.Min(end, cursor + sweep * (children[i].Entry.Bytes / total));
                if (next > cursor) Add(children[i], cursor, next - cursor, depth);
                cursor = next;
            }
        }

        void Add(VisualMapNode node, double start, double sweep, int depth)
        {
            segments.Add(new(node, width / 2, height / 2, hole + depth * ring,
                hole + (depth + 1) * ring, start, sweep, depth));
            if (node.Children.Count > 0) AddChildren(node, start, sweep, depth + 1);
        }
    }

    private static int Levels(VisualMapNode node) => node.Children
        .Where(child => child.Entry.Bytes > 0).Select(child => 1 + Levels(child)).DefaultIfEmpty(0).Max();
}
