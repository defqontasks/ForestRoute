using System.Globalization;
using ForestRoute.Core.Temperatures;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace ForestRoute.Controls;

/// <summary>Presentation only. All values, status and history come from the session service.</summary>
public sealed class TemperatureCard : UserControl
{
    private readonly StackPanel _body = new() { Spacing = 12 };
    private readonly Grid _tiles = FourColumns();
    private readonly StackPanel _advanced = new() { Spacing = 12 };
    private readonly TextBlock _message = Text("Checking local sensor sources…", 13);
    private readonly TextBlock _sources = Text("Sensor sources: not sampled yet", 12, "ForestMuted");
    private readonly TextBlock _pawnIo = Text(TemperatureMessages.PawnIo, 12, "ForestMuted");
    private readonly StackPanel _admin = new() { Spacing = 7 };
    private readonly Button _adminButton = new() { Content = "Restart as administrator", HorizontalAlignment = HorizontalAlignment.Left };
    private TemperatureSnapshot? _snapshot;
    private bool _isAdvanced;
    public event EventHandler? RestartRequested;

    public TemperatureCard()
    {
        var heading = new Grid();
        heading.Children.Add(Text("Temperatures", 19));
        var cadence = Text("Live · approximately every 2 seconds", 12, "ForestMuted");
        cadence.HorizontalAlignment = HorizontalAlignment.Right; cadence.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(cadence);
        _body.Children.Add(heading); _body.Children.Add(_message); _body.Children.Add(_tiles);
        _body.Children.Add(_advanced);
        _admin.Children.Add(Text(TemperatureMessages.Administrator, 13)); _admin.Children.Add(_adminButton);
        _adminButton.Click += (_, _) => RestartRequested?.Invoke(this, EventArgs.Empty);
        _body.Children.Add(_admin); _body.Children.Add(_pawnIo); _body.Children.Add(_sources);
        _body.Children.Add(Text("Min / max since app opened, while this page is visible. History keeps the last 3 minutes. Status bands are guidance, not hardware limits.", 11, "ForestMuted"));
        Content = new Border { Background = Brush("ForestSurface"), BorderBrush = Brush("ForestStroke"), BorderThickness = new(1),
            CornerRadius = new(14), Padding = new(18), Child = _body };
        _admin.Visibility = _pawnIo.Visibility = _advanced.Visibility = Visibility.Collapsed;
        foreach (var kind in Enum.GetValues<HardwareKind>()) AddTile(new(kind, null, SensorAvailability.NotPresent, "Waiting for the first local reading."));
    }

    public void SetAdvanced(bool advanced) { _isAdvanced = advanced; if (_snapshot is { } snapshot) Render(snapshot); }
    public void SetRestartEnabled(bool enabled) => _adminButton.IsEnabled = enabled;

    public void Render(TemperatureSnapshot snapshot)
    {
        _snapshot = snapshot;
        _message.Text = snapshot.Message ?? "";
        _message.Visibility = string.IsNullOrEmpty(snapshot.Message) ? Visibility.Collapsed : Visibility.Visible;
        _tiles.Children.Clear();
        foreach (var group in snapshot.Groups) AddTile(group);
        _admin.Visibility = snapshot.NeedsAdministrator ? Visibility.Visible : Visibility.Collapsed;
        _pawnIo.Visibility = snapshot.NeedsPawnIo ? Visibility.Visible : Visibility.Collapsed;
        _sources.Text = "Sensor sources: " + string.Join(" · ", snapshot.Sources.Select(s =>
            $"{s.Name}: {s.Sensors.Count} sensor{(s.Sensors.Count == 1 ? "" : "s")} ({AvailabilityLabel(s.Availability)})"));
        ToolTipService.SetToolTip(_sources, string.Join("\n", snapshot.Sources.Select(s => $"{s.Name}: {s.Reason}")));
        _advanced.Children.Clear(); _advanced.Visibility = _isAdvanced ? Visibility.Visible : Visibility.Collapsed;
        if (!_isAdvanced) return;

        _advanced.Children.Add(new Border { Height = 1, Background = Brush("ForestStroke") });
        var temperatures = snapshot.Sensors.Where(s => s.Reading.SensorKind == SensorKind.Temperature).ToArray();
        _advanced.Children.Add(TableHeader(true));
        foreach (var kind in Enum.GetValues<HardwareKind>())
        {
            var hardware = temperatures.Where(s => s.Reading.HardwareKind == kind).GroupBy(s => s.Reading.Hardware);
            if (!hardware.Any())
            {
                var missing = snapshot.Groups.First(g => g.Kind == kind);
                _advanced.Children.Add(Text($"{TemperatureMessages.Label(kind)} — Not available · {missing.Reason}", 12, "ForestMuted"));
            }
            foreach (var group in hardware)
            {
                _advanced.Children.Add(Text($"{TemperatureMessages.Label(kind)} · {group.Key}", 13));
                foreach (var sensor in group) _advanced.Children.Add(SensorRow(sensor, true));
            }
        }
        _advanced.Children.Add(Text("Hottest sensor history · last 3 minutes · °C", 13));
        var graphs = FourColumns();
        foreach (var group in snapshot.Groups)
        {
            var panel = new StackPanel { Spacing = 5 };
            panel.Children.Add(Text(TemperatureMessages.Label(group.Kind), 12, "ForestMuted"));
            if (group.Hottest is { } hottest)
            {
                panel.Children.Add(new TemperatureHistory(hottest.History, snapshot.Time));
                var name = Text(hottest.Reading.SensorName, 11, "ForestMuted");
                name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTipService.SetToolTip(name, hottest.Reading.Hardware + " · " + hottest.Reading.SensorName);
                panel.Children.Add(name);
            }
            else panel.Children.Add(Text("Not available", 12, "ForestMuted"));
            Grid.SetColumn(panel, graphs.Children.Count); graphs.Children.Add(panel);
        }
        _advanced.Children.Add(graphs);
        var ancillary = snapshot.Sensors.Where(s => s.Reading.SensorKind != SensorKind.Temperature).ToArray();
        if (ancillary.Length > 0)
        {
            _advanced.Children.Add(Text("Fans & voltages", 15));
            _advanced.Children.Add(TableHeader(false));
            foreach (var group in ancillary.GroupBy(s => s.Reading.Hardware))
            {
                _advanced.Children.Add(Text(group.Key, 12, "ForestMuted"));
                foreach (var sensor in group) _advanced.Children.Add(SensorRow(sensor, false));
            }
        }
        foreach (var source in snapshot.Sources)
            _advanced.Children.Add(Text($"{source.Name}: {source.Reason}", 11, "ForestMuted"));
    }

    private void AddTile(TemperatureGroup group)
    {
        var body = new StackPanel { Spacing = 7 };
        body.Children.Add(Text(TemperatureMessages.Label(group.Kind), 13, "ForestMuted"));
        body.Children.Add(Text(group.Hottest?.Current is { } value ? Format(value, "°C") : "Not available", group.Hottest is null ? 16 : 25));
        if (group.Hottest?.Status is { } status) body.Children.Add(Chip(status));
        var detail = Text(group.Hottest?.Reading.SensorName ?? group.Reason, 11, "ForestMuted");
        detail.TextWrapping = TextWrapping.NoWrap; detail.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(detail, group.Hottest is { } sensor ? sensor.Reading.Hardware + " · " + sensor.Reading.SensorName : group.Reason);
        body.Children.Add(detail);
        var tile = new Border { Padding = new(12), BorderBrush = Brush("ForestSubtleStroke"), BorderThickness = new(1), CornerRadius = new(10), Child = body };
        Grid.SetColumn(tile, _tiles.Children.Count); _tiles.Children.Add(tile);
    }

    private static Grid Table(bool status)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < (status ? 4 : 3); i++) grid.ColumnDefinitions.Add(new() { Width = new GridLength(105) });
        return grid;
    }
    private static Grid TableHeader(bool status)
    {
        var grid = Table(status);
        foreach (string title in status ? new[] { "Sensor", "Current", "Min", "Max", "Status" } : new[] { "Sensor", "Current", "Min", "Max" })
            AddCell(grid, Text(title, 12, "ForestMuted"));
        return grid;
    }
    private static Grid SensorRow(TrackedSensor sensor, bool status)
    {
        var grid = Table(status);
        var label = Text(sensor.Reading.SensorName, 12); label.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(label, sensor.Reading.Id); AddCell(grid, label);
        AddCell(grid, Text(sensor.Current is { } current ? Format(current, sensor.Reading.Unit) : "Not available", 12));
        AddCell(grid, Text(Format(sensor.Min, sensor.Reading.Unit), 12));
        AddCell(grid, Text(Format(sensor.Max, sensor.Reading.Unit), 12));
        if (status) AddCell(grid, sensor.Status is { } band ? Chip(band) : Text("Not available", 11, "ForestMuted"));
        return grid;
    }
    private static void AddCell(Grid grid, FrameworkElement cell) { Grid.SetColumn(cell, grid.Children.Count); grid.Children.Add(cell); }
    private static Border Chip(TemperatureStatus status)
    {
        string resource = status switch { TemperatureStatus.Hot => "ForestDanger", TemperatureStatus.Warm => "ForestAmber", _ => "ForestAccent" };
        var chip = new Border { CornerRadius = new(6), Padding = new(7, 2, 7, 2), HorizontalAlignment = HorizontalAlignment.Left,
            BorderBrush = Brush(resource), BorderThickness = new(1), Child = Text(status.ToString(), 11, resource) };
        AutomationProperties.SetName(chip, status.ToString()); return chip;
    }
    internal static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    private static string AvailabilityLabel(SensorAvailability state) => state switch
    {
        SensorAvailability.NeedsAdministrator => "needs administrator", SensorAvailability.DriverNotInstalled => "driver not installed",
        SensorAvailability.NotPresent => "not present", SensorAvailability.VirtualMachine => "virtual machine",
        SensorAvailability.Error => "error", _ => "available"
    };
    private static TextBlock Text(string text, double size, string color = "ForestText") => new()
    { Text = text, FontSize = size, Foreground = Brush(color), TextWrapping = TextWrapping.Wrap, FontWeight = size >= 15 ? FontWeights.SemiBold : FontWeights.Normal };
    private static Grid FourColumns()
    {
        var grid = new Grid { ColumnSpacing = 12 };
        for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        return grid;
    }
    private static string Format(double value, string unit) => value.ToString(unit == "V" ? "0.00" : "0.#", CultureInfo.CurrentCulture) + " " + unit;
}

internal sealed class TemperatureHistory : Canvas
{
    private readonly IReadOnlyList<SensorPoint> _points;
    private readonly DateTimeOffset _now;
    public TemperatureHistory(IReadOnlyList<SensorPoint> points, DateTimeOffset now)
    {
        _points = points; _now = now; Height = 54;
        AutomationProperties.SetName(this, "Temperature history in degrees Celsius, last three minutes");
        SizeChanged += (_, _) => Draw();
    }
    private void Draw()
    {
        Children.Clear(); double width = ActualWidth;
        if (width <= 0) return;
        foreach (double y in new[] { Height / 2, Height - 1 }) Children.Add(new Line
        { X2 = width, Y1 = y, Y2 = y, Stroke = TemperatureCard.Brush("ForestStroke"), StrokeThickness = 1, StrokeDashArray = new() { 3, 5 } });
        var segment = new List<Point>(); DateTimeOffset? previous = null;
        void Flush()
        {
            if (segment.Count >= 2)
            {
                var area = new Polygon { Fill = TemperatureCard.Brush("ForestAccent"), Opacity = 0.08 };
                area.Points.Add(new(segment[0].X, Height)); foreach (var p in segment) area.Points.Add(p); area.Points.Add(new(segment[^1].X, Height)); Children.Add(area);
                var line = new Polyline { Stroke = TemperatureCard.Brush("ForestAccent"), StrokeThickness = 2 };
                foreach (var p in segment) line.Points.Add(p); Children.Add(line);
            }
            segment.Clear();
        }
        foreach (var point in _points)
        {
            if (previous is { } last && point.Time - last > TimeSpan.FromSeconds(5)) Flush();
            previous = point.Time;
            if (point.Value is not { } value) { Flush(); continue; }
            double x = width * (1 - (_now - point.Time).TotalSeconds / SensorTracker.HistoryWindow.TotalSeconds);
            if (x < 0) continue;
            segment.Add(new(x, Height - 2 - value / 125 * (Height - 4)));
        }
        Flush();
    }
}
