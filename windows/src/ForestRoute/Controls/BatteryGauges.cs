using ForestRoute.Core.Battery;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace ForestRoute.Controls;

public sealed class BatteryChargeGauge : UserControl
{
    private readonly Border _fill;
    private readonly TextBlock _symbol;

    public BatteryChargeGauge()
    {
        var canvas = new Canvas { Width = 300, Height = 120 };
        var outline = new Border { Width = 286, Height = 116, CornerRadius = new(26), BorderThickness = new(3),
            BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 119, 166, 143)), Background = Brush("ForestBackground") };
        Canvas.SetTop(outline, 2); canvas.Children.Add(outline);
        var terminal = new Border { Width = 10, Height = 44, CornerRadius = new(0, 5, 5, 0), Background = outline.BorderBrush };
        Canvas.SetLeft(terminal, 288); Canvas.SetTop(terminal, 38); canvas.Children.Add(terminal);
        _fill = new Border { Height = 92, CornerRadius = new(15), Background = new LinearGradientBrush
        {
            StartPoint = new(0, 0), EndPoint = new(1, 0), GradientStops =
            [new GradientStop { Color = ColorHelper.FromArgb(255, 97, 215, 68), Offset = 0 },
             new GradientStop { Color = ColorHelper.FromArgb(255, 180, 255, 116), Offset = 1 }]
        } };
        Canvas.SetLeft(_fill, 12); Canvas.SetTop(_fill, 14); canvas.Children.Add(_fill);
        _symbol = new TextBlock { Width = 286, Height = 95, TextAlignment = TextAlignment.Center, FontSize = 44,
            FontFamily = new FontFamily("Segoe Fluent Icons"), Padding = new Thickness(0, 22, 0, 0) };
        canvas.Children.Add(_symbol);
        Content = new Viewbox { Child = canvas, Stretch = Stretch.Uniform };
        IsTabStop = false;
    }

    public void Update(BatterySnapshot snapshot)
    {
        _fill.Width = 262 * Math.Clamp(snapshot.ChargePercent ?? 0, 0, 100) / 100d;
        _fill.Visibility = snapshot.ChargePercent is > 0 ? Visibility.Visible : Visibility.Collapsed;
        _symbol.Text = snapshot.ChargePercent is null ? "?" : snapshot.IsCharging == true ? "\uE945" : "";
        _symbol.FontFamily = new FontFamily(snapshot.ChargePercent is null ? "Segoe UI" : "Segoe Fluent Icons");
        _symbol.Foreground = Brush(snapshot.ChargePercent is >= 50 ? "ForestBackground" : "ForestMuted");
        AutomationProperties.SetName(this, $"Battery charge: {snapshot.ChargeText}. {snapshot.StatusText}");
    }
    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}

public sealed class BatteryHealthGauge : UserControl
{
    private readonly Polyline _arc = new() { StrokeThickness = 8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly TextBlock _value = new() { TextAlignment = TextAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

    public BatteryHealthGauge()
    {
        var grid = new Grid { Width = 124, Height = 124 };
        grid.Children.Add(new Ellipse { Width = 112, Height = 112, StrokeThickness = 8, Stroke = (Brush)Application.Current.Resources["ForestTrack"] });
        _arc.Stroke = (Brush)Application.Current.Resources["ForestAccent"];
        var canvas = new Canvas(); canvas.Children.Add(_arc); grid.Children.Add(canvas);
        _value.VerticalAlignment = VerticalAlignment.Center; _value.Margin = new Thickness(14);
        grid.Children.Add(_value);
        Content = new Viewbox { Child = grid, Stretch = Stretch.Uniform };
    }

    public void Update(BatterySnapshot snapshot)
    {
        _value.Text = snapshot.HealthText;
        _value.FontSize = snapshot.HealthPercent.HasValue ? 27 : 15;
        _arc.Points.Clear();
        if (snapshot.HealthPercent is { } health)
        {
            double sweep = Math.Clamp(health, 0, 100) / 100 * 2 * Math.PI;
            int segments = Math.Max(1, (int)Math.Ceiling(sweep * 30));
            for (int i = 0; i <= segments; i++)
            {
                double angle = -Math.PI / 2 + sweep * i / segments;
                _arc.Points.Add(new Point(62 + 56 * Math.Cos(angle), 62 + 56 * Math.Sin(angle)));
            }
        }
        AutomationProperties.SetName(this, $"Battery health: {snapshot.HealthText}");
    }
}

/// <summary>A thick capacity track with a textual accessibility label, including unavailable readings.</summary>
public sealed class BatteryCapacityBar : UserControl
{
    private readonly Grid _track = new();
    private readonly Border _fill = new() { CornerRadius = new(8) };
    public Brush BarBrush { get => _fill.Background; set => _fill.Background = value; }
    public double Value
    {
        set
        {
            double fraction = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 100);
            _track.ColumnDefinitions[0].Width = new GridLength(fraction, GridUnitType.Star);
            _track.ColumnDefinitions[1].Width = new GridLength(100 - fraction, GridUnitType.Star);
            _fill.Visibility = fraction > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public BatteryCapacityBar()
    {
        Height = 16;
        _track.ColumnDefinitions.Add(new ColumnDefinition()); _track.ColumnDefinitions.Add(new ColumnDefinition());
        _fill.Background = (Brush)Application.Current.Resources["ForestLimeFill"];
        _track.Children.Add(_fill);
        Content = new Border { Background = (Brush)Application.Current.Resources["ForestTrack"], CornerRadius = new(8), Child = _track };
        Value = 0;
    }
}
