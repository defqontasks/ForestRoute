using ForestRoute.Core.Comparison;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Exporting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace ForestRoute.Views;

public sealed partial class ComparePage : Page, IAsyncDisposable
{
    private const int PageSize = 200;
    private readonly ExplorerPage _explorer;
    private readonly ReportExportAction _export;
    private readonly Action _showDiskUsage;
    private readonly CancellationTokenSource _lifetime = new();
    private SavedScanSnapshot? _before, _after;
    private ScanComparisonResult? _result;
    private ScanChange[] _filtered = [];
    private Task _operation = Task.CompletedTask;
    private bool _ready, _busy, _closed;
    private int _page;

    public ComparePage(ExplorerPage explorer, Action showDiskUsage)
    {
        _explorer = explorer;
        _showDiskUsage = showDiskUsage;
        InitializeComponent();
        _export = new(ExportButton, Notice, token =>
        {
            var before = _before; var after = _after; var result = _result;
            ScanChangeKind? filter = ChangeFilter.SelectedIndex > 0 ? (ScanChangeKind)(ChangeFilter.SelectedIndex - 1) : null;
            return Task.Run(() => before is null || after is null || result is null ? null :
                ExportReports.Compare(before, after, result, filter, token), token);
        });
        _ready = true;
        _explorer.FrameChanged += ScanChanged;
        UpdateControls();
    }

    private void ScanChanged(ExplorerFrame _) => UpdateControls();
    private void DiskUsage_Click(object sender, RoutedEventArgs e) => _showDiskUsage();
    private static bool IsBefore(object sender) => (sender as Button)?.Tag as string == "Before";

    private void Current_Click(object sender, RoutedEventArgs e)
    {
        bool before = IsBefore(sender);
        long generation = _explorer.CurrentGeneration;
        StartOperation(async () =>
        {
            var snapshot = await _explorer.GetComparisonSnapshotAsync(generation, _lifetime.Token);
            if (_closed) return;
            if (snapshot is null) throw new InvalidOperationException("Complete a Disk Usage scan first. Running, cancelled or failed scans cannot be saved for comparison.");
            await SelectAsync(before, snapshot, "Current scan");
        });
    }

    private void Load_Click(object sender, RoutedEventArgs e)
    {
        bool before = IsBefore(sender);
        StartOperation(async () =>
        {
            var picker = new FileOpenPicker(XamlRoot.ContentIslandEnvironment.AppWindowId) { CommitButtonText = "Load snapshot" };
            picker.FileTypeFilter.Add(".frscan");
            picker.FileTypeFilter.Add(".json");
            var file = await picker.PickSingleFileAsync();
            if (_closed || file is null) return;
            var snapshot = await Task.Run(() => ScanSnapshotStore.LoadAsync(file.Path, _lifetime.Token));
            if (!_closed) await SelectAsync(before, snapshot, Path.GetFileName(file.Path));
        });
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var snapshot = IsBefore(sender) ? _before : _after;
        if (snapshot is null) return;
        StartOperation(async () =>
        {
            var picker = new FileSavePicker(XamlRoot.ContentIslandEnvironment.AppWindowId)
            {
                SuggestedFileName = $"ForestRoute-{snapshot.CapturedAtUtc.ToLocalTime():yyyyMMdd-HHmmss}",
                DefaultFileExtension = ".frscan", CommitButtonText = "Save snapshot",
            };
            picker.FileTypeChoices.Add("ForestRoute scan snapshot", new List<string> { ".frscan" });
            var file = await picker.PickSaveFileAsync();
            if (_closed || file is null) return;
            await Task.Run(() => ScanSnapshotStore.SaveAsync(file.Path, snapshot, _lifetime.Token));
            ShowNotice("Snapshot saved", $"Load this snapshot in either comparison slot later: {file.Path}", InfoBarSeverity.Success);
        });
    }

    private async Task SelectAsync(bool before, SavedScanSnapshot snapshot, string source)
    {
        if (before) _before = snapshot; else _after = snapshot;
        var root = before ? BeforeRoot : AfterRoot;
        var details = before ? BeforeDetails : AfterDetails;
        root.Text = snapshot.Root;
        ToolTipService.SetToolTip(root, snapshot.Root);
        details.Text = $"{snapshot.CapturedAtUtc.ToLocalTime():dd MMM yyyy HH:mm:ss} · {snapshot.Entries.Count:N0} entries · {source}";
        await CompareAsync();
    }

    private async Task CompareAsync()
    {
        _result = null; _filtered = []; _page = 0;
        Summary.Text = "Choose a before and after snapshot.";
        ShowPage();
        if (_before is null || _after is null) return;
        EmptyDescription.Text = "Comparing snapshots…";
        try
        {
            var result = await Task.Run(() => ScanComparison.Compare(_before, _after, _lifetime.Token));
            if (_closed) return;
            _result = result;
            Summary.Text = $"{result.Added:N0} added · {result.Removed:N0} removed · {result.Grown:N0} grown";
            await ApplyFilterAsync();
            if (_closed) return;
            string beforeSize = result.BeforeBytes is { } oldSize ? SizeText.Format(oldSize) : "Unknown";
            string afterSize = result.AfterBytes is { } newSize ? SizeText.Format(newSize) : "Unknown";
            StatusText.Text = $"Root logical size: {beforeSize} → {afterSize}." +
                (result.UncertainEntries > 0 ? $" {result.UncertainEntries:N0} entries could not be fully compared because scan coverage or sizes were unknown." : "") +
                (_before.CapturedAtUtc > _after.CapturedAtUtc ? " Before is newer than After; changes follow the selected direction." : "");
        }
        catch
        {
            if (!_closed) EmptyDescription.Text = "These snapshots could not be compared. Check the message below and choose compatible snapshots.";
            throw;
        }
    }

    private void Swap_Click(object sender, RoutedEventArgs e) => StartOperation(async () =>
    {
        (_before, _after) = (_after, _before);
        (BeforeRoot.Text, AfterRoot.Text) = (AfterRoot.Text, BeforeRoot.Text);
        (BeforeDetails.Text, AfterDetails.Text) = (AfterDetails.Text, BeforeDetails.Text);
        ToolTipService.SetToolTip(BeforeRoot, BeforeRoot.Text);
        ToolTipService.SetToolTip(AfterRoot, AfterRoot.Text);
        await CompareAsync();
    });

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    { if (_ready) StartOperation(ApplyFilterAsync); }

    private async Task ApplyFilterAsync()
    {
        int selection = ChangeFilter.SelectedIndex;
        var changes = _result?.Changes;
        var rows = await Task.Run(() =>
        {
            List<ScanChange> filtered = [];
            foreach (var row in changes ?? [])
            {
                _lifetime.Token.ThrowIfCancellationRequested();
                if (selection == 0 || (int)row.Kind == selection - 1) filtered.Add(row);
            }
            return filtered.ToArray();
        });
        if (_closed) return;
        _filtered = rows; _page = 0;
        ShowPage();
    }

    private void ShowPage()
    {
        ChangesList.ItemsSource = _filtered.Skip(_page * PageSize).Take(PageSize).ToArray();
        PageCount.Text = _filtered.Length == 0 ? "0 changes" :
            $"{_page * PageSize + 1:N0}–{Math.Min((_page + 1) * PageSize, _filtered.Length):N0} of {_filtered.Length:N0}";
        EmptyDescription.Visibility = _filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyDescription.Text = _result is not null ? _result.UncertainEntries > 0
            ? "No confirmed changes in this view. Some entries could not be compared; see the coverage details below."
            : "No added, removed or grown items in this view." :
            "Nothing to compare yet. Scan a folder in Disk Usage or load a saved snapshot into both slots.";
        UpdateControls();
    }

    private void Row_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        SelectedPath.Text = ChangesList.SelectedItem is ScanChange row
            ? Path.Combine(_after?.Root ?? _before?.Root ?? "", row.RelativePath) : "";
        ToolTipService.SetToolTip(SelectedPath, SelectedPath.Text);
    }

    private void Previous_Click(object sender, RoutedEventArgs e) { if (_page > 0) { _page--; ShowPage(); } }
    private void Next_Click(object sender, RoutedEventArgs e) { if ((_page + 1) * PageSize < _filtered.Length) { _page++; ShowPage(); } }

    private void StartOperation(Func<Task> action)
    {
        if (_closed || _busy) return;
        _operation = RunOperationAsync(action);
    }

    private async Task RunOperationAsync(Func<Task> action)
    {
        _busy = true; Notice.IsOpen = false; UpdateControls();
        try { await action(); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { ShowNotice("Snapshot action could not finish", ex.Message); }
        finally { _busy = false; if (!_closed) UpdateControls(); }
    }

    private void UpdateControls()
    {
        if (!_ready || _closed) return;
        bool available = !_busy;
        _export.SetAvailable(available && _result is not null);
        bool current = _explorer.CurrentFrame?.State == ExplorerState.Completed &&
            _explorer.CurrentFrame.Generation == _explorer.CurrentGeneration;
        BeforeCurrent.IsEnabled = AfterCurrent.IsEnabled = available && current;
        BeforeLoad.IsEnabled = AfterLoad.IsEnabled = available;
        BeforeSave.IsEnabled = available && _before is not null;
        AfterSave.IsEnabled = available && _after is not null;
        SwapButton.IsEnabled = available && _before is not null && _after is not null;
        ChangeFilter.IsEnabled = available && _result is not null;
        PreviousButton.IsEnabled = available && _page > 0;
        NextButton.IsEnabled = available && (_page + 1) * PageSize < _filtered.Length;
        BusyProgress.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        if (_result is null) StatusText.Text = current
            ? "Use current to capture the completed scan, then Save snapshot to keep it. Selected snapshots stay fixed when Disk Usage changes."
            : "Scan a folder in Disk Usage or load saved snapshots. Use current becomes available when a scan completes.";
    }

    private void ShowNotice(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Warning)
    { if (_closed) return; Notice.Title = title; Notice.Message = message; Notice.Severity = severity; Notice.IsOpen = true; }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        _explorer.FrameChanged -= ScanChanged;
        _lifetime.Cancel();
        await _operation;
        await _export.DisposeAsync();
        _lifetime.Dispose();
    }
}
