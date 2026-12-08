using ForestRoute.Core.Duplicates;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Views;

public sealed partial class OldFilesPage : Page, IAsyncDisposable
{
    private readonly ExplorerPage _explorer;
    private readonly Action _showDiskUsage;
    private readonly DispatcherTimer _timer;
    private readonly HashSet<long> _recycledNodes = [];
    private ExplorerFrame? _frame;
    private OldFilesResult? _result;
    private OldFilesFilter? _filter;
    private CancellationTokenSource? _refreshCancellation;
    private Task _refreshTask = Task.CompletedTask;
    private bool _ready, _active, _closed, _dirty = true, _refreshing, _acting;
    private int _version, _page;

    public OldFilesPage(ExplorerPage explorer, Action showDiskUsage)
    {
        InitializeComponent();
        _explorer = explorer;
        _showDiskUsage = showDiskUsage;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Refresh();
        CutoffDate.MinDate = new DateTimeOffset(1601, 1, 1, 0, 0, 0, TimeSpan.Zero);
        CutoffDate.MaxDate = DateTimeOffset.Now;
        CutoffDate.Date = DateTimeOffset.Now.AddYears(-1);
        _ready = true;
        ApplyFilter();
        explorer.FrameChanged += ApplyFrame;
        if (explorer.CurrentFrame is { } frame) ApplyFrame(frame);
    }

    public void SetActive(bool active)
    {
        if (_closed) return;
        _active = active;
        if (active) { _timer.Start(); ApplyFilter(); }
        else { _timer.Stop(); _refreshCancellation?.Cancel(); _dirty = true; }
    }

    private void ApplyFrame(ExplorerFrame frame)
    {
        if (_closed) return;
        if (_frame?.Generation != frame.Generation)
        {
            _recycledNodes.Clear();
            InvalidateResults();
            Notice.IsOpen = false;
        }
        _dirty |= _frame?.Totals != frame.Totals || _frame?.State != frame.State;
        _frame = frame;
        ScanRoot.Text = frame.State == ExplorerState.Empty ? "No Disk Usage scan yet" : frame.Root;
        ToolTipService.SetToolTip(ScanRoot, frame.Root);
        ScanProgress.Visibility = frame.IsScanning ? Visibility.Visible : Visibility.Collapsed;
        ScanProgress.IsIndeterminate = frame.IsScanning;
        UpdateStatus();
        UpdateButtons();
    }

    private void InvalidateResults()
    {
        _version++;
        _refreshCancellation?.Cancel();
        _dirty = true; _page = 0; _result = null;
        FilesList.ItemsSource = null;
        ResultCount.Text = "0 files";
        UpdateButtons();
    }

    private void ApplyFilter()
    {
        if (!_ready || _closed) return;
        CutoffDate.Visibility = AgeBucket.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        InvalidateResults();
        _filter = null;
        Notice.IsOpen = false;
        var field = DateField.SelectedIndex == 1 ? OldFileDateField.LastAccess : OldFileDateField.LastWrite;
        try
        {
            if (AgeBucket.SelectedIndex == 2)
            {
                if (CutoffDate.Date is not { } date)
                    throw new ArgumentException("Choose a custom date to show files strictly before that date.");
                // The selected calendar date means midnight in this PC's local time zone.
                var cutoff = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified));
                _filter = new(field, new DateTimeOffset(cutoff));
            }
            else _filter = OldFilesFilter.OlderThanYears(field, DateTimeOffset.UtcNow, AgeBucket.SelectedIndex + 1);
            string label = field == OldFileDateField.LastAccess ? "Last access" : "Last write";
            DateHeading.Text = label;
            FilterDescription.Text = $"{label} strictly before {_filter.CutoffUtc.ToLocalTime():dd MMM yyyy HH:mm:ss} (local time). Oldest first; hard-link names remain separate.";
        }
        catch (ArgumentException ex)
        {
            FilterDescription.Text = "Choose a valid cutoff date.";
            ShowNotice("Choose a date", ex.Message);
        }
        UpdateStatus();
        Refresh();
    }

    private void Refresh()
    {
        if (!_active || _closed || _refreshing || _acting || !_dirty || _filter is null ||
            _frame is null || _frame.State == ExplorerState.Empty) return;
        _refreshTask = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _refreshing = true; _dirty = false;
        int version = _version;
        long generation = _frame!.Generation;
        using var cancellation = new CancellationTokenSource();
        _refreshCancellation = cancellation;
        UpdateButtons();
        try
        {
            var result = await _explorer.GetOldFilesAsync(generation, _filter!, _page,
                new HashSet<long>(_recycledNodes), cancellation.Token);
            if (_closed || !_active || cancellation.IsCancellationRequested || version != _version ||
                generation != _explorer.CurrentGeneration) { _dirty = true; return; }
            if (result is null) { _dirty = true; return; }
            long? selected = (FilesList.SelectedItem as OldFileRow)?.Id;
            bool changed = _result is null || !_result.Files.SequenceEqual(result.Files);
            _result = result;
            _page = result.Page;
            if (changed)
            {
                FilesList.ItemsSource = result.Files;
                FilesList.SelectedItem = result.Files.FirstOrDefault(file => file.Id == selected);
            }
            ResultCount.Text = result.PageText;
            UpdateStatus();
        }
        catch (OperationCanceledException) { _dirty = true; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (!_closed) ShowNotice("Unable to filter files", ex.Message); }
        finally
        {
            _refreshCancellation = null;
            _refreshing = false;
            if (!_closed) UpdateButtons();
        }
    }

    private void UpdateStatus()
    {
        bool empty = _frame?.State is null or ExplorerState.Empty;
        EmptyDescription.Visibility = _result?.Files.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyDescription.Text = empty ? "Start a scan from Disk Usage to see older files here." :
            _filter is null ? "Choose a valid cutoff date." : _result is null ? "Preparing older files from Disk Usage…" :
            _result.TotalFiles == 0 && _result.MissingDates > 0 ? "No files with an available date match this filter. Try last write or another cutoff." :
            "No files match this date filter. Choose another age or scan another folder.";
        StatusText.Text = empty ? "No scan yet. Go to Disk Usage and choose Scan." : _frame!.StateText +
            (_frame.IsScanning ? " · Results update as the scan runs." : " · Latest Disk Usage scan.");
        if (_result is { } result) StatusText.Text += $" {result.MissingDates:N0} files omitted because the selected date is unavailable.";
        if (_recycledNodes.Count > 0) StatusText.Text += " Rescan Disk Usage to update its tree and totals.";
    }

    private void UpdateButtons()
    {
        if (!_ready) return;
        bool current = !_closed && !_acting && _result?.Generation == _explorer.CurrentGeneration;
        bool selected = current && FilesList.SelectedItem is OldFileRow;
        RevealButton.IsEnabled = RecycleButton.IsEnabled = selected;
        PreviousButton.IsEnabled = current && !_refreshing && _result?.HasPrevious == true;
        NextButton.IsEnabled = current && !_refreshing && _result?.HasNext == true;
        RefreshButton.IsEnabled = !_closed && !_acting;
        DateField.IsEnabled = AgeBucket.IsEnabled = CutoffDate.IsEnabled = !_acting;
        SelectedPath.Text = (FilesList.SelectedItem as OldFileRow)?.Path ?? "Select a file to reveal or recycle it.";
        ToolTipService.SetToolTip(SelectedPath, SelectedPath.Text);
    }

    private void DiskUsage_Click(object sender, RoutedEventArgs e) => _showDiskUsage();
    private void Filter_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilter();
    private void Date_Changed(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args) => ApplyFilter();
    private void Refresh_Click(object sender, RoutedEventArgs e) => ApplyFilter();
    private void File_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void Previous_Click(object sender, RoutedEventArgs e) => ChangePage(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => ChangePage(1);
    private void ChangePage(int delta)
    {
        if (_result is null || _acting || _refreshing) return;
        _page = Math.Max(0, _page + delta); _version++; _dirty = true;
        Refresh();
    }

    private async void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (_acting || _closed || FilesList.SelectedItem is not OldFileRow file || _result is not { } result) return;
        _acting = true; UpdateButtons();
        try
        {
            if (await _explorer.RevealFileAsync(result.Generation, file.Id))
            { if (!_closed) _showDiskUsage(); }
            else ShowNotice("Scan changed", "Refresh Old Files to reveal a file from the current scan.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ShowNotice("Unable to reveal file", ex.Message); }
        finally { _acting = false; if (!_closed) UpdateButtons(); }
    }

    private async void Recycle_Click(object sender, RoutedEventArgs e)
    {
        if (_acting || _closed || FilesList.SelectedItem is not OldFileRow file || _result is not { } result) return;
        _acting = true; _refreshCancellation?.Cancel(); UpdateButtons();
        try
        {
            var risk = new DeleteRiskClassifier().Classify(file.Path);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = "Send to Recycle Bin?",
                Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = file.Path +
                    "\n\nSend this one file name to the Windows Recycle Bin? Age alone does not mean a file is unnecessary." +
                    (result.Filter.Field == OldFileDateField.LastAccess ? "\n\nLast access can be stale or disabled; it does not prove this file is unused." : "") +
                    (file.Node.Flags.HasFlag(NodeFlags.HardLink) ? "\n\nThis file has hard links. Other names remain and its storage may not be freed." : "") +
                    (risk.Level == DeleteRiskLevel.None ? "" : "\n\n" + risk.Message) },
                PrimaryButtonText = "Send to Recycle Bin", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed) return;
            if (result.Generation != _explorer.CurrentGeneration)
                throw new IOException("The Disk Usage scan changed. Review the latest results first.");
            await WindowsRecycleBin.RecycleAsync(file.Node,
                Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId));
            if (_closed) return;
            if (result.Generation == _explorer.CurrentGeneration)
            {
                _recycledNodes.Add(file.Id);
                InvalidateResults();
                UpdateStatus();
            }
            ShowNotice("Sent to Recycle Bin", "Run a new Disk Usage scan to update its tree and totals.", InfoBarSeverity.Success);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ShowNotice("File was not recycled", ex.Message); }
        finally { _acting = false; if (!_closed) { UpdateButtons(); Refresh(); } }
    }

    private void ShowNotice(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Warning)
    { if (_closed) return; Notice.Title = title; Notice.Message = message; Notice.Severity = severity; Notice.IsOpen = true; }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true; _timer.Stop();
        _explorer.FrameChanged -= ApplyFrame;
        _refreshCancellation?.Cancel();
        await _refreshTask;
    }
}
