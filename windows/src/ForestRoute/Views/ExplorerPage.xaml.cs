using System.Collections.ObjectModel;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using ForestRoute.Core.Duplicates;
using ForestRoute.Core.Comparison;
using ForestRoute.Core.Exporting;
using ForestRoute.Core.Permissions;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using VirtualKey = Windows.System.VirtualKey;
using Windows.Foundation;

namespace ForestRoute.Views;

public sealed partial class ExplorerPage : Page, IAsyncDisposable
{
    private readonly ExplorerSettings _settings = new();
    private readonly AdministratorAccess _administratorAccess = new();
    private FolderAccessDialog? _permissionsDialog;
    private bool _restartPending;
    private readonly ObservableCollection<ExplorerRowViewModel> _rows = [];
    private readonly ExplorerController _controller;
    private readonly ReportExportAction _export;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherTimer _searchTimer;
    private ExplorerFrame? _frame;
    private string _selectedRoot = "";
    private ScanExclusionSettings _exclusions = new();
    private DriveCapacity? _capacity;
    private bool _descending = true;
    private sealed record DriveCapacity(string Root, long Total, long Free);
    public sealed record DriveChoice(string Root, string Label);
    private bool _loaded, _ready, _closed, _starting, _suppressSearch;

    public ExplorerFrame? CurrentFrame => _frame;
    public long CurrentGeneration => _controller.Generation;
    public Task<ExportReport?> GetExportReportAsync(ExportView view, CancellationToken token) =>
        _controller.GetExportReportAsync(CurrentGeneration, view, token);
    public Task<SavedScanSnapshot?> GetComparisonSnapshotAsync(long generation, CancellationToken token) =>
        _controller.GetComparisonSnapshotAsync(generation, token);
    public Task<OldFilesResult?> GetOldFilesAsync(long generation, OldFilesFilter filter, int page,
        IReadOnlySet<long> excluded, CancellationToken cancellationToken) =>
        _controller.GetOldFilesAsync(generation, filter, page, excluded, cancellationToken);
    public Task<DuplicateScanSnapshot?> GetDuplicateSnapshotAsync(long generation) =>
        _controller.GetDuplicateSnapshotAsync(generation);
    public event Action<ExplorerFrame>? FrameChanged;
    public void SetLargestFilesLimit(int limit) => _controller.SetLargestFilesLimit(limit);
    public void SetFileTypesView(string filter, FileTypeSort sort, bool descending) =>
        _controller.SetFileTypesView(filter, sort, descending);
    public Task<VisualMapSnapshot?> GetVisualMapAsync(long generation, bool allocated, int depth, long? rootId = null) =>
        _controller.GetVisualMapAsync(generation, allocated, depth, rootId);

    public Task<bool> RevealNodeAsync(long generation, long id)
    {
        if (_closed || generation != _controller.Generation) return Task.FromResult(false);
        ClearSearch();
        return _controller.RevealNodeAsync(generation, id);
    }

    public Task<bool> RevealFileAsync(long generation, long id)
    {
        if (_closed || generation != _controller.Generation) return Task.FromResult(false);
        ClearSearch();
        return _controller.RevealFileAsync(generation, id);
    }

    public ExplorerPage()
    {
        InitializeComponent();
        _dispatcher = DispatcherQueue;
        TreeList.ItemsSource = _rows;
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); _controller!.Search(SearchInput.Text); };
        _controller = new ExplorerController(PublishAsync);
        _export = new(ExportButton, Notice, token => GetExportReportAsync(ExportView.DiskUsage, token));
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            Task<string?> lastRoot = Task.Run(_settings.LoadLastRootAsync);
            Task<string[]> drives = ExplorerSettings.GetDriveRootsAsync();
            Task<ScanExclusionSettings> exclusions = Task.Run(_settings.LoadScanExclusionsAsync);
            await Task.WhenAll(lastRoot, drives, exclusions);
            _exclusions = await exclusions;
            if (_closed) return;
            var choices = (await drives).Select(root => new DriveChoice(root, DriveLabel(root))).ToList();
            string root = await lastRoot ?? choices.FirstOrDefault()?.Root ?? "";
            var selected = choices.FirstOrDefault(choice => string.Equals(choice.Root, root, StringComparison.OrdinalIgnoreCase));
            if (selected is null && root.Length > 0) { selected = new(root, FolderLabel(root)); choices.Add(selected); }
            Drives.ItemsSource = choices;
            Drives.SelectedItem = selected;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ShowNotice("Settings unavailable", ex.Message); }
        finally { _ready = true; if (!_closed) SetBusy(false); }
    }

    private Task PublishAsync(ExplorerFrame frame)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(() =>
        {
            try
            {
                if (!_closed && frame.Generation == _controller.Generation) ApplyFrame(frame);
                completion.TrySetResult();
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        })) completion.TrySetResult();
        return completion.Task;
    }

    private void ApplyFrame(ExplorerFrame frame)
    {
        if (!_dispatcher.HasThreadAccess) throw new InvalidOperationException("Explorer UI requires its dispatcher.");
        if (_frame is null || !_frame.Breadcrumbs.SequenceEqual(frame.Breadcrumbs))
            Breadcrumbs.ItemsSource = frame.Breadcrumbs;
        if (_frame is null || _frame.Generation != frame.Generation || _frame.CurrentPath != frame.CurrentPath ||
            _frame.Search != frame.Search || _frame.Page != frame.Page)
            _rows.Clear();

        // Reconcile the bounded page without replacing ItemsSource or unchanged rows each tick.
        for (int i = 0; i < frame.Rows.Count; i++)
        {
            ExplorerRow row = frame.Rows[i];
            if (i < _rows.Count && _rows[i].Row.Id == row.Id) { _rows[i].Update(row, i); continue; }
            int existing = -1;
            for (int j = i + 1; j < _rows.Count; j++)
                if (_rows[j].Row.Id == row.Id) { existing = j; break; }
            if (existing >= 0) { _rows.Move(existing, i); _rows[i].Update(row, i); }
            else { var model = new ExplorerRowViewModel(row); model.Update(row, i); _rows.Insert(i, model); }
        }
        while (_rows.Count > frame.Rows.Count) _rows.RemoveAt(_rows.Count - 1);

        if (frame.RevealFileId is { } revealId)
        {
            var selected = _rows.FirstOrDefault(row => row.Row.Id == revealId);
            TreeList.SelectedItem = selected;
            // Let the shell show Disk Usage before measuring and scrolling its list.
            if (selected is not null) _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!_closed && _frame?.Generation == frame.Generation && _rows.Contains(selected))
                    TreeList.ScrollIntoView(selected, ScrollIntoViewAlignment.Leading);
            });
        }

        StatusText.Text = frame.StateText + (frame.Totals?.RefreshStatus is { } refresh ? " · " + refresh : "");
        var totals = frame.Totals;
        RingSize.Text = SizeText.Format(frame.ShowAllocated ? totals?.AllocatedBytes ?? 0 : totals?.LogicalBytes ?? 0) +
            (frame.ShowAllocated && totals?.UnknownSizes > 0 ? " + ?" : "");
        ItemsValue.Text = (Math.Max(0, (totals?.Nodes ?? 0) - 1)).ToString("N0");
        RootHint.Visibility = frame.Breadcrumbs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(RingSize, "Scanned file bytes, excluding the scan root. " +
            $"Unknown sizes: {totals?.UnknownSizes ?? 0:N0}; unknown identities: {totals?.UnknownIdentities ?? 0:N0}. " +
            "Hard-link bytes are counted once; directory metadata and file-system overhead are excluded.");
        ToolTipService.SetToolTip(StatusText, $"{StatusText.Text}. Files: {totals?.Files ?? 0:N0}; folders: {Math.Max(0, (totals?.Directories ?? 0) - 1):N0}; errors: {totals?.Errors ?? 0:N0}. Double-click or Enter opens a folder; arrow keys expand or collapse.");
        ScanProgress.Visibility = frame.IsScanning ? Visibility.Visible : Visibility.Collapsed;
        ScanProgress.IsIndeterminate = frame.IsScanning;
        PageText.Text = frame.PageText;
        PreviousButton.IsEnabled = frame.HasPrevious;
        NextButton.IsEnabled = frame.HasNext;
        EmptyPanel.Visibility = frame.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = frame.Search.Length > 0 ? "No names match your search in this scan." : frame.State switch
        {
            ExplorerState.Empty => "Choose a folder or drive to explore its disk usage.",
            ExplorerState.Scanning => "Reading the folder… Results appear as they arrive.",
            ExplorerState.Cancelled => "Scan cancelled before any results arrived. Choose Scan to try again.",
            ExplorerState.Failed => "The scan could not be completed. Check the path and error below.",
            _ => "No entries found.",
        };
        PermissionBanner.Visibility = frame.PermissionSkippedFolders > 0 ? Visibility.Visible : Visibility.Collapsed;
        var accessNotice = new FolderAccessNotice(_administratorAccess.Status);
        PermissionText.Text = accessNotice.Summary(frame.PermissionSkippedFolders);
        PermissionStatus.Text = accessNotice.StatusText;
        if ((frame.State == ExplorerState.Failed || totals?.Errors > frame.PermissionSkippedFolders) && frame.Error is { } error &&
            (error != _frame?.Error || frame.Generation != _frame?.Generation || frame.State != _frame?.State))
            ShowNotice(frame.State == ExplorerState.Failed ? "Scan failed" : "Scan error", error,
                frame.State == ExplorerState.Failed ? InfoBarSeverity.Error : InfoBarSeverity.Warning);
        _frame = frame;
        _export.SetAvailable(frame.Totals?.Nodes > 0 && frame.Generation == CurrentGeneration);
        SetBusy(_starting || frame.IsScanning);
        if (frame.IsScanning && frame.CancellationRequested) ScanButton.IsEnabled = false;
        FrameChanged?.Invoke(frame);
    }

    private void SetBusy(bool busy)
    {
        FullRescanButton.IsEnabled = ExclusionsButton.IsEnabled = _ready && !busy;
        ChooseButton.IsEnabled = Drives.IsEnabled = _ready && !busy;
        ScanButton.IsEnabled = _ready && (!busy || _frame?.CancellationRequested != true);
        ScanLabel.Text = busy ? "Cancel" : "Scan";
        ScanGlyph.Glyph = busy ? "\uE71A" : "\uE768";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ScanButton, busy ? "Cancel scan" : "Scan");
    }

    private void ShowNotice(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Warning)
    {
        if (_closed) return;
        Notice.Title = title;
        Notice.Message = message;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }

    private async Task StartScanAsync(bool forceFullRescan = false)
    {
        if (_closed || _starting || _frame?.IsScanning == true) return;
        string root = _selectedRoot.Trim();
        if (root.Length == 0) { ShowNotice("Choose a scan root", "Select a drive, choose a folder, or enter a folder path."); return; }
        _starting = true;
        SetBusy(true);
        Notice.IsOpen = false;
        ClearSearch();
        try
        {
            Task scan = _controller.StartAsync(root, new ScanOptions
            { Exclusions = _exclusions.GetScanRules(), SkipSystemDirectories = false, ForceFullRescan = forceFullRescan });
            try { await Task.Run(() => _settings.SaveLastRootAsync(root)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { ShowNotice("Last folder could not be saved", ex.Message); }
            await scan;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ShowNotice("Unable to start scan", ex.Message); }
        finally
        {
            _starting = false;
            if (!_closed) SetBusy(_frame?.IsScanning == true);
        }
    }

    private async void FullRescan_Click(object sender, RoutedEventArgs e) => await StartScanAsync(forceFullRescan: true);

    private async void Exclusions_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _starting || _frame?.IsScanning == true) return;
        var dialog = new ExclusionsDialog(_exclusions) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed) return;
        ScanExclusionSettings settings = dialog.Settings;
        try
        {
            await Task.Run(() => _settings.SaveScanExclusionsAsync(settings));
            _exclusions = settings;
            ShowNotice("Exclusions saved", "The next scan will use these rules and rebuild its cache.", InfoBarSeverity.Informational);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ShowNotice("Exclusions could not be saved", ex.Message); }
    }

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker(XamlRoot.ContentIslandEnvironment.AppWindowId) { CommitButtonText = "Scan folder" };
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || _closed) return;
            SelectRoot(folder.Path);
            await StartScanAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ShowNotice("Folder picker unavailable", ex.Message); }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_starting || _frame?.IsScanning == true)
        { _controller.Cancel(); ScanButton.IsEnabled = false; StatusText.Text = "Cancelling… Partial results remain available"; }
        else await StartScanAsync();
    }
    private async void Drives_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Drives.SelectedItem is not DriveChoice choice) return;
        _selectedRoot = choice.Root;
        RootHint.Text = choice.Root;
        ToolTipService.SetToolTip(Drives, choice.Root);
        await RefreshCapacityAsync(choice.Root);
    }
    private void SelectRoot(string root)
    {
        var choices = ((IEnumerable<DriveChoice>?)Drives.ItemsSource)?.ToList() ?? [];
        var choice = choices.FirstOrDefault(c => c.Root.Equals(root, StringComparison.OrdinalIgnoreCase));
        if (choice is null) { choice = new(root, FolderLabel(root)); choices.Add(choice); Drives.ItemsSource = choices; }
        Drives.SelectedItem = choice;
        _selectedRoot = root;
    }
    private static string FolderLabel(string root) => Path.GetFileName(Path.TrimEndingDirectorySeparator(root)) is { Length: > 0 } name ? name : root;
    private static string DriveLabel(string root) => $"{root.TrimEnd('\\')} Local Disk";
    private async Task RefreshCapacityAsync(string root)
    {
        DriveTitle.Text = Path.TrimEndingDirectorySeparator(root).Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(root) ?? ""), StringComparison.OrdinalIgnoreCase)
            ? DriveLabel(root) : FolderLabel(root);
        ToolTipService.SetToolTip(DriveTitle, root);
        _capacity = null;
        ApplyCapacity();
        var capacity = await Task.Run(() =>
        {
            try
            {
                string? volume = Path.GetPathRoot(root);
                if (string.IsNullOrEmpty(volume)) return null;
                var drive = new DriveInfo(volume);
                return drive.IsReady ? new DriveCapacity(volume, drive.TotalSize, drive.TotalFreeSpace) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        });
        if (_closed || _selectedRoot != root) return;
        _capacity = capacity;
        ApplyCapacity();
    }
    private void ApplyCapacity()
    {
        double percent = _capacity is { Total: > 0 } drive ? Math.Clamp(100.0 * (drive.Total - drive.Free) / drive.Total, 0, 100) : 0;
        UsedColumn.Width = new GridLength(percent, GridUnitType.Star);
        FreeColumn.Width = new GridLength(100 - percent, GridUnitType.Star);
        UsedValue.Text = _capacity is { } d ? SizeText.Format(d.Total - d.Free) : "—";
        FreeValue.Text = _capacity is { } f ? SizeText.Format(f.Free) : "—";
        UsageValue.Text = _capacity is null ? "—" : $"{percent:0}%";
        CapacityText.Text = _capacity is { } c
            ? $"{SizeText.Format(c.Total - c.Free)} used of {SizeText.Format(c.Total)} ({percent:0}%) · {c.Root}"
            : "Drive capacity is unavailable for this location.";
        ToolTipService.SetToolTip(CapacityText, "Drive capacity includes all files, system storage and file-system overhead. The ring's number is the scanned file total.");
        // Arc uses a fixed local coordinate system; its extent represents drive usage.
        double angle = Math.Min(percent, 99.999) / 100 * Math.PI * 2;
        var figure = new PathFigure { StartPoint = new Point(90, 12.5), IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(90 + 77.5 * Math.Sin(angle), 90 - 77.5 * Math.Cos(angle)),
            Size = new Size(77.5, 77.5), IsLargeArc = percent > 50, SweepDirection = SweepDirection.Clockwise,
        });
        var geometry = new PathGeometry(); geometry.Figures.Add(figure); UsageArc.Data = geometry;
        UsageArc.Visibility = percent > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Logical_Click(object sender, RoutedEventArgs e) => SetSizeMode(false);
    private void Allocated_Click(object sender, RoutedEventArgs e) => SetSizeMode(true);
    private void SetSizeMode(bool allocated)
    {
        LogicalButton.Style = (Style)Application.Current.Resources[allocated ? "ForestQuietButton" : "ForestScanButton"];
        AllocatedButton.Style = (Style)Application.Current.Resources[allocated ? "ForestScanButton" : "ForestQuietButton"];
        _controller.SetSizeDisplay(allocated);
    }
    private void SortSize_Click(object sender, RoutedEventArgs e)
    {
        _descending = !_descending;
        SortGlyph.Glyph = _descending ? "\uE70D" : "\uE70E";
        _controller.SortSize(_descending);
    }
    private async void Permissions_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _restartPending || _permissionsDialog is not null ||
            _frame is not { PermissionSkippedFolders: > 0 } frame) return;
        _permissionsDialog = new FolderAccessDialog(_administratorAccess.Status, frame) { XamlRoot = XamlRoot };
        ContentDialogResult choice;
        try { choice = await _permissionsDialog.ShowAsync(); }
        finally { _permissionsDialog = null; }
        if (_closed || choice != ContentDialogResult.Primary) return;

        _restartPending = true;
        try
        {
            var result = await _administratorAccess.RestartAsync(() => ((App)Application.Current).CloseForRestart());
            if (result == AdministratorRestartResult.Cancelled)
                ShowNotice("Administrator restart cancelled", "Your current session and scan results are still available. Keep using ForestRoute as usual.", InfoBarSeverity.Informational);
            else if (result == AdministratorRestartResult.Failed)
                ShowNotice("Could not restart as administrator", "Windows could not start the administrator session. Your current session is still running; you can continue using all tools.");
        }
        finally { _restartPending = false; }
    }
    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    { if (_suppressSearch || _searchTimer is null) return; _searchTimer.Stop(); _searchTimer.Start(); }
    private void ClearSearch()
    { _searchTimer.Stop(); _suppressSearch = true; SearchInput.Text = ""; _suppressSearch = false; }
    private void Navigate(long id) { ClearSearch(); _controller.Navigate(id); }
    private void Breadcrumbs_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    { if (args.Item is ExplorerBreadcrumb crumb) Navigate(crumb.Id); }
    private void Expand_Click(object sender, RoutedEventArgs e)
    { if ((sender as FrameworkElement)?.DataContext is ExplorerRowViewModel row) _controller.Toggle(row.Row.Id); }
    private void TreeList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // A double-click on blank space or a chevron must not open the previously selected row.
        for (DependencyObject? element = e.OriginalSource as DependencyObject;
             element is not null && element != TreeList; element = VisualTreeHelper.GetParent(element))
        {
            if (element is Button) return;
            if (element is ListViewItem item)
            {
                if (item.Content is ExplorerRowViewModel row && row.Row.IsDirectory) Navigate(row.Row.Id);
                return;
            }
        }
    }
    private void TreeList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is Button) return;
        if (TreeList.SelectedItem is not ExplorerRowViewModel row || !row.Row.IsDirectory) return;
        if (e.Key == VirtualKey.Enter) { Navigate(row.Row.Id); e.Handled = true; }
        else if (e.Key == VirtualKey.Right || e.Key == VirtualKey.Left)
        {
            if ((e.Key == VirtualKey.Right) != row.Row.IsExpanded) _controller.Toggle(row.Row.Id);
            e.Handled = true;
        }
    }
    private void Previous_Click(object sender, RoutedEventArgs e) => _controller.ChangePage(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => _controller.ChangePage(1);

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        _permissionsDialog?.Hide();
        _searchTimer.Stop();
        await _controller.DisposeAsync();
        await _export.DisposeAsync();
    }
}
