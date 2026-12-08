using ForestRoute.Core.Health;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace ForestRoute.Controls;

public sealed class HealthTile : UserControl
{
    private readonly TextBlock _value = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _secondary = new() { FontSize = 19, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _caption = new() { FontSize = 12 };
    private readonly Canvas _chart = new() { Height = 48, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly MetricHistory _history = new(), _other = new();
    private readonly Color _color;
    private readonly double? _fixedMaximum;
    private readonly bool _largeValue;
    private bool _advanced;

    public HealthTile(string title, string glyph, Color color, string caption, bool largeValue, double? fixedMaximum = null)
    {
        _color = color; _fixedMaximum = fixedMaximum; _largeValue = largeValue;
        var colorBrush = new SolidColorBrush(color);
        var body = new Grid { Padding = new Thickness(16), RowSpacing = 6 };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            body.RowDefinitions.Add(new RowDefinition { Height = height });
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        heading.Children.Add(new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(ColorHelper.FromArgb(255, 27, 61, 60)),
            Child = new FontIcon { Glyph = glyph, FontSize = 19, Foreground = colorBrush } });
        heading.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(heading);
        var values = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        values.Children.Add(_value); values.Children.Add(_secondary);
        Grid.SetRow(values, 1); body.Children.Add(values);
        Grid.SetRow(_chart, 2); body.Children.Add(_chart);
        _caption.Text = caption; _caption.Foreground = (Brush)Application.Current.Resources["ForestMuted"];
        Grid.SetRow(_caption, 3); body.Children.Add(_caption);
        Content = new Border { Background = (Brush)Application.Current.Resources["ForestSurface"], BorderBrush = (Brush)Application.Current.Resources["ForestStroke"],
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = body };
        _chart.SizeChanged += (_, _) => Draw();
        SetAdvanced(false);
        Update(HealthText.Unavailable, "", null);
    }

    public void SetAdvanced(bool advanced)
    {
        _advanced = advanced;
        Height = advanced ? 176 : 244;
        _chart.Height = advanced ? 24 : 48;
        _caption.Visibility = advanced ? Visibility.Collapsed : Visibility.Visible;
        SetValueSize(); Draw();
    }

    private void SetValueSize() => _value.FontSize = _value.Text.Contains(HealthText.Unavailable, StringComparison.Ordinal)
        ? 17 : _largeValue ? (_advanced ? 28 : 34) : (_advanced ? 18 : 22);

    public void Update(string value, string secondary, double? sample, double? other = null)
    {
        _value.Text = value; _secondary.Text = secondary;
        _secondary.Visibility = string.IsNullOrEmpty(secondary) ? Visibility.Collapsed : Visibility.Visible;
        _secondary.FontSize = _advanced ? 17 : 20;
        SetValueSize(); _history.Add(sample); _other.Add(other); Draw();
    }

    public void ClearHistory() { _history.Clear(); _other.Clear(); Draw(); }

    private void Draw()
    {
        double width = _chart.ActualWidth, height = _chart.Height;
        if (width <= 0) return;
        _chart.Children.Clear();
        var stroke = (Brush)Application.Current.Resources["ForestStroke"];
        foreach (double y in new[] { height / 2, height - 1 })
            _chart.Children.Add(new Line { X1 = 0, X2 = width, Y1 = y, Y2 = y, Stroke = stroke, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 5 } });
        var primary = _history.Values; var secondary = _other.Values;
        double maximum = _fixedMaximum ?? Math.Max(1, primary.Concat(secondary).Select(v => v ?? 0).DefaultIfEmpty(0).Max() * 1.15);
        DrawSeries(primary, maximum, width, height, _color, true);
        DrawSeries(secondary, maximum, width, height, ColorHelper.FromArgb(255, 165, 196, 194), false);
    }

    private void DrawSeries(IReadOnlyList<double?> values, double maximum, double width, double height, Color color, bool fill)
    {
        var points = new List<Point>();
        void Flush()
        {
            if (points.Count > 1)
            {
                if (fill)
                {
                    var polygon = new Polygon { Fill = new SolidColorBrush(color) { Opacity = 0.1 } };
                    polygon.Points.Add(new Point(points[0].X, height));
                    foreach (var point in points) polygon.Points.Add(point);
                    polygon.Points.Add(new Point(points[^1].X, height)); _chart.Children.Add(polygon);
                }
                var line = new Polyline { Stroke = new SolidColorBrush(color), StrokeThickness = fill ? 2 : 1.5 };
                foreach (var point in points) line.Points.Add(point);
                _chart.Children.Add(line);
            }
            points.Clear();
        }
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is not { } value) { Flush(); continue; }
            points.Add(new Point((40 - values.Count + i) * width / 39, height - 2 - Math.Clamp(value / maximum, 0, 1) * (height - 4)));
        }
        Flush();
    }
}
