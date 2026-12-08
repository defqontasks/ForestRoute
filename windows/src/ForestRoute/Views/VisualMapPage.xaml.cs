using ForestRoute.Core.Exploration;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;

namespace ForestRoute.Views;

public sealed partial class VisualMapPage : Page, IAsyncDisposable
{
    private const string KeyboardHint = "Tab moves between items; Enter or Space zooms.";
    private readonly ExplorerPage _explorer;
    private readonly Action _showDiskUsage;
    private readonly DispatcherTimer _refreshTimer, _resizeTimer;
    private readonly List<Button> _buttons = [];
    private readonly SortedSet<int> _visibleDepths = [];
    private readonly VisualMapNavigation _navigation = new();
    // Muted woodland colours, shared by both layouts. Indexes follow VisualMapCategory.
    private readonly SolidColorBrush[] _categories =
    [
        Brush(36, 91, 64), Brush(67, 104, 139), Brush(115, 91, 136), Brush(137, 90, 72),
        Brush(51, 119, 116), Brush(139, 113, 53), Brush(109, 103, 124), Brush(66, 113, 85),
        Brush(75, 87, 83), Brush(32, 54, 56),
    ];
    private readonly SolidColorBrush[] _depthColours = [Brush(36, 91, 64), Brush(63, 127, 83), Brush(103, 159, 103)];
    private readonly SolidColorBrush _parentBrush = Brush(18, 48, 38);
    private ExplorerFrame? _frame;
    private VisualMapSnapshot? _snapshot;
    private bool _ready, _active, _closed, _refreshing, _dirty = true, _opening, _pointerWithin;
    private int _viewVersion;
    private bool Sunburst => Header.IsAdvanced && LayoutInput.SelectedIndex == 1;
    private bool ColourByDepth => Header.IsAdvanced && ColourInput.SelectedIndex == 1;
    private bool Allocated => Header.IsAdvanced && MetricInput.SelectedIndex == 1;

    public VisualMapPage(ExplorerPage explorer, Action showDiskUsage)
    {
        InitializeComponent();
        _explorer = explorer;
        _showDiskUsage = showDiskUsage;
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); Render(); };
        _explorer.FrameChanged += ApplyFrame;
        Header.ModeChanged += Mode_Changed;
        AdvancedOptions.Visibility = Header.IsAdvanced ? Visibility.Visible : Visibility.Collapsed;
        _ready = true;
        if (explorer.CurrentFrame is { } frame) ApplyFrame(frame);
    }

    public void SetActive(bool active)
    {
        if (_closed) return;
        _active = active;
        _pointerWithin = false;
        if (active) { _refreshTimer.Start(); _ = RefreshAsync(force: true); }
        else { _refreshTimer.Stop(); _resizeTimer.Stop(); }
    }

    private void ApplyFrame(ExplorerFrame frame)
    {
        if (_closed) return;
        if (_frame?.Generation != frame.Generation)
        {
            _viewVersion++;
            _snapshot = null;
            _navigation.Reset();
            MapCanvas.Children.Clear();
            _buttons.Clear();
            Legend.Children.Clear();
            UpdateNavigation();
            CellDetail.Text = KeyboardHint;
            TotalText.Text = "Waiting for scan totals";
        }
        _dirty |= _frame?.Totals != frame.Totals || _frame?.State != frame.State || _snapshot is null;
        _frame = frame;
        ScanRoot.Text = frame.State == ExplorerState.Empty ? "No Disk Usage scan yet" : frame.Root;
        ToolTipService.SetToolTip(ScanRoot, frame.Root);
        ScanProgress.Visibility = frame.IsScanning ? Visibility.Visible : Visibility.Collapsed;
        ScanProgress.IsIndeterminate = frame.IsScanning;
        StatusText.Text = frame.State == ExplorerState.Empty ? "No scan yet. Go to Disk Usage and choose Scan."
            : frame.StateText + (frame.IsScanning
                ? " · Building map… Updates pause while pointing at or focusing an item."
                : " · Latest Disk Usage scan.");
        if (frame.Totals?.UnknownIdentities > 0) StatusText.Text += " Files with unknown IDs remain separate.";
        UpdateEmptyText();
    }

    private void UpdateEmptyText()
    {
        EmptyText.Visibility = _snapshot?.Root.Entry.Bytes > 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Text = _frame?.State switch
        {
            null or ExplorerState.Empty => "Start a scan in Disk Usage to see its visual map.",
            ExplorerState.Scanning => "Building map…",
            _ when _snapshot is null => "Building map…",
            _ => "No Items to Map.\nNo positive known bytes for this measure. Try logical size or scan another folder.",
        };
    }

    private async Task RefreshAsync(bool force = false)
    {
        if (!_active || _closed || _refreshing || !_dirty || _frame is not { } frame) return;
        // Do not move a target under the pointer or remove a keyboard-focused item.
        if (!force && _snapshot is not null && (_pointerWithin || FocusedCell() is not null)) return;
        _refreshing = true;
        _dirty = false;
        int version = _viewVersion;
        bool allocated = Allocated;
        int depth = Header.IsAdvanced ? DepthInput.SelectedIndex + 1 : VisualMapBuilder.MaximumDepth;
        try
        {
            var snapshot = await _explorer.GetVisualMapAsync(frame.Generation, allocated, depth, _navigation.RootId);
            if (_closed || !_active || version != _viewVersion || frame.Generation != _frame?.Generation)
            { _dirty = true; return; }
            bool changed = !ReferenceEquals(snapshot?.Root, _snapshot?.Root) || snapshot?.ShowAllocated != _snapshot?.ShowAllocated;
            _snapshot = snapshot;
            if (snapshot is not null) _navigation.Apply(snapshot);
            UpdateNavigation();
            TotalText.Text = snapshot is null ? "No scan totals yet" : SizeDescription(snapshot.Root.Entry, allocated) +
                (allocated ? " · Size on disk" : " · Logical size");
            if (changed) Render();
            UpdateEmptyText();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_closed) return;
            Notice.Title = "Unable to prepare map";
            Notice.Message = ex.Message;
            Notice.IsOpen = true;
        }
        finally { _refreshing = false; }
    }

    private Button? FocusedCell() => XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is Button button &&
        _buttons.Contains(button) ? button : null;

    private void Render()
    {
        if (!_active || _closed) return;
        var focused = FocusedCell()?.Tag as VisualMapNode;
        MapCanvas.Children.Clear();
        _buttons.Clear();
        _visibleDepths.Clear();
        Legend.Children.Clear();
        if (_snapshot is not { } snapshot) return;
        if (focused is null) CellDetail.Text = KeyboardHint;
        double width = MapCanvas.ActualWidth, height = MapCanvas.ActualHeight;
        if (Sunburst)
        {
            var segments = SunburstLayout.Create(snapshot.Root, width, height);
            foreach (var segment in segments)
            {
                var button = new Button
                {
                    Style = (Style)Resources["MapSegmentButton"], Content = SegmentGeometry(segment),
                    Width = width, Height = height, UseLayoutRounding = false,
                    Background = Colour(segment.Node, segment.Depth),
                };
                AddButton(button, segment.Node, snapshot, segment.Depth);
            }
            if (segments.Count > 0 && segments[0].InnerRadius >= 22)
            {
                double hole = segments[0].InnerRadius;
                var label = new TextBlock
                {
                    Text = "Current\nview",
                    Width = hole * 1.6, TextAlignment = TextAlignment.Center, FontSize = 11,
                    TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
                };
                Canvas.SetLeft(label, width / 2 - hole * 0.8); Canvas.SetTop(label, height / 2 - 16);
                MapCanvas.Children.Add(label);
            }
        }
        else
        {
            foreach (TreemapCell cell in TreemapLayout.Create(snapshot.Root, width, height))
            {
                if (cell.HasVisibleChildren)
                {
                    var outline = new Rectangle { Width = cell.Bounds.Width, Height = cell.Bounds.Height,
                        Fill = _parentBrush, Stroke = Colour(cell.Node, cell.Depth), StrokeThickness = 1, IsHitTestVisible = false };
                    Canvas.SetLeft(outline, cell.Bounds.X); Canvas.SetTop(outline, cell.Bounds.Y);
                    MapCanvas.Children.Add(outline);
                }
                var bounds = cell.HitBounds;
                double gap = Math.Min(1, Math.Min(bounds.Width, bounds.Height) / 4);
                var label = new StackPanel { Spacing = 2, IsHitTestVisible = false };
                if (bounds.Width >= 48 && bounds.Height >= 20)
                    label.Children.Add(new TextBlock { Text = cell.Node.Entry.Name, FontSize = 12,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                if (!cell.HasVisibleChildren && bounds.Width >= 64 && bounds.Height >= 42)
                    label.Children.Add(new TextBlock { Text = SizeDescription(cell.Node.Entry, snapshot.ShowAllocated), FontSize = 12,
                        TextTrimming = TextTrimming.CharacterEllipsis });
                var button = new Button
                {
                    Style = (Style)Resources["MapCellButton"], Content = label,
                    Width = bounds.Width - gap, Height = bounds.Height - gap, UseLayoutRounding = false,
                    Background = Colour(cell.Node, cell.Depth),
                };
                Canvas.SetLeft(button, bounds.X); Canvas.SetTop(button, bounds.Y);
                AddButton(button, cell.Node, snapshot, cell.Depth);
            }
        }
        UpdateLegend();
        if (focused is not null)
            _buttons.FirstOrDefault(button => button.Tag is VisualMapNode node &&
                node.Entry.Id == focused.Entry.Id && node.IsAggregate == focused.IsAggregate)?.Focus(FocusState.Keyboard);
    }

    private static PathGeometry SegmentGeometry(SunburstSegment segment)
    {
        Point At(double radius, double angle) => new(segment.CenterX + radius * Math.Sin(angle),
            segment.CenterY - radius * Math.Cos(angle));
        var figure = new PathFigure { StartPoint = At(segment.OuterRadius, segment.StartAngle), IsClosed = true, IsFilled = true };
        // Two arcs also handle a complete 360-degree ring (one arc with coincident ends is empty).
        double mid = segment.StartAngle + segment.SweepAngle / 2, end = segment.StartAngle + segment.SweepAngle;
        void Arc(double radius, double angle, SweepDirection direction) => figure.Segments.Add(new ArcSegment
        { Point = At(radius, angle), Size = new Size(radius, radius), SweepDirection = direction, IsLargeArc = false });
        Arc(segment.OuterRadius, mid, SweepDirection.Clockwise);
        Arc(segment.OuterRadius, end, SweepDirection.Clockwise);
        figure.Segments.Add(new LineSegment { Point = At(segment.InnerRadius, end) });
        Arc(segment.InnerRadius, mid, SweepDirection.Counterclockwise);
        Arc(segment.InnerRadius, segment.StartAngle, SweepDirection.Counterclockwise);
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    private void AddButton(Button button, VisualMapNode node, VisualMapSnapshot snapshot, int depth)
    {
        string detail = $"{node.Entry.Name} · {SizeDescription(node.Entry, snapshot.ShowAllocated)} ({node.Entry.Bytes:N0} B)" +
            (snapshot.ShowAllocated ? " · Size on disk" : " · Logical size") + $"\n{node.Entry.Path}\n" +
            (node.IsAggregate ? "Open the containing folder in Disk Usage." : node.Entry.Id == snapshot.Root.Entry.Id
                ? "Current map item. Use Back to return." : "Click to zoom. Use Back to return.");
        button.Tag = node;
        AutomationProperties.SetName(button, detail);
        ToolTipService.SetToolTip(button, detail);
        button.PointerEntered += (_, _) => ShowDetail(detail);
        button.GotFocus += (_, _) => ShowDetail(detail);
        button.Click += async (_, _) =>
        {
            if (snapshot.Generation != _frame?.Generation) return;
            if (node.IsAggregate) await RevealAsync(snapshot.Generation, node.Entry.Id);
            else if (_navigation.Zoom(snapshot, node)) await NavigateAsync();
        };
        button.KeyDown += MapItem_KeyDown;
        MapCanvas.Children.Add(button);
        _buttons.Add(button);
        _visibleDepths.Add(depth);
    }

    private void MapItem_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        int delta = e.Key is VirtualKey.Right or VirtualKey.Down ? 1 : e.Key is VirtualKey.Left or VirtualKey.Up ? -1 : 0;
        if (delta == 0 || sender is not Button button) return;
        int index = _buttons.IndexOf(button);
        if (index < 0) return;
        _buttons[(index + delta + _buttons.Count) % _buttons.Count].Focus(FocusState.Keyboard);
        e.Handled = true;
    }

    private SolidColorBrush Colour(VisualMapNode node, int depth) => ColourByDepth
        ? _depthColours[depth % _depthColours.Length] : _categories[(int)VisualMapCategories.For(node)];

    private void UpdateLegend()
    {
        if (_buttons.Count == 0) return;
        if (ColourByDepth)
            foreach (int i in _visibleDepths)
                Add($"Depth {i + 1}", _depthColours[i]);
        else
            foreach (var category in _buttons.Select(button => VisualMapCategories.For((VisualMapNode)button.Tag)).Distinct().Order())
                Add(category.ToString(), _categories[(int)category]);

        void Add(string name, SolidColorBrush colour)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            item.Children.Add(new Rectangle { Width = 10, Height = 10, Fill = colour, RadiusX = 2, RadiusY = 2 });
            item.Children.Add(new TextBlock { Text = name, FontSize = 12 });
            Legend.Children.Add(item);
        }
    }

    private void UpdateNavigation()
    {
        BackButton.IsEnabled = _navigation.CanGoBack;
        RootButton.IsEnabled = _snapshot is not null;
        Breadcrumbs.Children.Clear();
        for (int i = 0; i < _navigation.Breadcrumbs.Count; i++)
        {
            int index = i;
            var entry = _navigation.Breadcrumbs[i];
            var button = new Button { Content = entry.Name, MaxWidth = 210, Style = (Style)Application.Current.Resources["ForestButton"],
                IsEnabled = i < _navigation.Breadcrumbs.Count - 1 };
            ToolTipService.SetToolTip(button, entry.Path);
            AutomationProperties.SetName(button, "Map folder: " + entry.Path);
            button.Click += async (_, _) => { if (_navigation.GoTo(index)) await NavigateAsync(); };
            Breadcrumbs.Children.Add(button);
        }
    }

    private async Task NavigateAsync()
    {
        _viewVersion++;
        _snapshot = null;
        _dirty = true;
        UpdateNavigation();
        Render();
        UpdateEmptyText();
        await RefreshAsync(force: true);
    }

    private void ShowDetail(string detail)
    {
        CellDetail.Text = detail.Replace('\n', ' ');
        ToolTipService.SetToolTip(CellDetail, detail);
    }

    private static string SizeDescription(VisualMapEntry entry, bool allocated) =>
        SizeText.Format(entry.Bytes) + (allocated && entry.UnknownSizes > 0 ? " + ?" : "");
    private static SolidColorBrush Brush(byte red, byte green, byte blue) => new(ColorHelper.FromArgb(255, red, green, blue));

    private async Task RevealAsync(long generation, long id)
    {
        if (_opening || _closed) return;
        _opening = true;
        Notice.IsOpen = false;
        try
        {
            bool revealed = await _explorer.RevealNodeAsync(generation, id);
            if (_closed) return;
            if (revealed) _showDiskUsage();
            else
            {
                Notice.Title = "Scan changed";
                Notice.Message = "This item belongs to an earlier scan. Refreshing the current map.";
                Notice.IsOpen = true;
                _dirty = true;
                await RefreshAsync(force: true);
            }
        }
        finally { _opening = false; }
    }

    private async void Options_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _closed) return;
        await NavigateAsync();
    }
    private void Appearance_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_closed) Render();
    }
    private async void Mode_Changed(object? sender, EventArgs e)
    {
        if (!_ready || _closed) return;
        AdvancedOptions.Visibility = Header.IsAdvanced ? Visibility.Visible : Visibility.Collapsed;
        await NavigateAsync();
    }
    private void Map_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_ready || !_active || _closed) return;
        _resizeTimer.Stop(); _resizeTimer.Start();
    }
    private void Map_PointerEntered(object sender, PointerRoutedEventArgs e) => _pointerWithin = true;
    private void Map_PointerExited(object sender, PointerRoutedEventArgs e) => _pointerWithin = false;
    private void DiskUsage_Click(object sender, RoutedEventArgs e) => _showDiskUsage();
    private async void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_navigation.Back()) await NavigateAsync();
    }
    private async void Root_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is { } snapshot) await RevealAsync(snapshot.Generation, snapshot.Root.Entry.Id);
    }

    public ValueTask DisposeAsync()
    {
        _closed = true;
        _refreshTimer.Stop(); _resizeTimer.Stop();
        _explorer.FrameChanged -= ApplyFrame;
        Header.ModeChanged -= Mode_Changed;
        return ValueTask.CompletedTask;
    }
}
