using System.Diagnostics;
using ForestRoute.Core.Duplicates;
using ForestRoute.Core.Exploration;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Views;

public sealed partial class DuplicatesPage : Page, IAsyncDisposable
{
    private readonly ExplorerPage _explorer;
    private readonly Action _showDiskUsage;
    private readonly DuplicateFinder _finder = new();
    private ExplorerFrame? _frame;
    private DuplicateResult? _result;
    private CancellationTokenSource? _cancellation;
    private Task _analysis = Task.CompletedTask;
    private readonly HashSet<long> _recycledNodes = [];
    private bool _busy, _acting, _closed;

    public DuplicatesPage(ExplorerPage explorer, Action showDiskUsage)
    {
        InitializeComponent();
        _explorer = explorer;
        _showDiskUsage = showDiskUsage;
        explorer.FrameChanged += ApplyFrame;
        if (explorer.CurrentFrame is { } frame) ApplyFrame(frame);
    }

    private void ApplyFrame(ExplorerFrame frame)
    {
        if (_closed) return;
        if (_frame?.Generation != frame.Generation)
        {
            _cancellation?.Cancel();
            _result = null;
            _recycledNodes.Clear();
            ShowGroups();
            Notice.IsOpen = false;
        }
        _frame = frame;
        ScanRoot.Text = frame.State == ExplorerState.Empty ? "No Disk Usage scan yet" : frame.Root;
        ToolTipService.SetToolTip(ScanRoot, frame.Root);
        if (!_busy) UpdateStatus();
        UpdateButtons();
    }

    private async void Find_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _acting || _closed) return;
        _analysis = AnalyzeAsync();
        await _analysis;
    }

    private async Task AnalyzeAsync()
    {
        if (_frame is null || _frame.State == ExplorerState.Empty) return;
        long generation = _explorer.CurrentGeneration;
        _cancellation?.Dispose();
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        _busy = true; _result = null;
        Notice.IsOpen = false;
        ShowGroups(); UpdateButtons();
        Progress.Visibility = Visibility.Visible; Progress.IsIndeterminate = true;
        StatusText.Text = "Grouping files by size…";
        try
        {
            var snapshot = await _explorer.GetDuplicateSnapshotAsync(generation);
            cancellation.Token.ThrowIfCancellationRequested();
            if (snapshot is null) throw new IOException("The scan changed. Choose Find duplicates again.");
            // Disk Usage deliberately retains its totals until the next scan. Do not
            // offer names successfully recycled by this page again in that snapshot.
            if (_recycledNodes.Count > 0)
                snapshot = snapshot with { Nodes = snapshot.Nodes.Where(n => !_recycledNodes.Contains(n.Id)).ToArray() };
            var progress = new Progress<DuplicateProgress>(value =>
            {
                if (_closed || !ReferenceEquals(_cancellation, cancellation) || cancellation.IsCancellationRequested ||
                    _explorer.CurrentGeneration != generation) return;
                StatusText.Text = $"Comparing same-size files: {value.Completed:N0} of {value.Candidates:N0}";
                Progress.IsIndeterminate = false;
                Progress.Maximum = Math.Max(1, value.Candidates); Progress.Value = value.Completed;
            });
            var result = await _finder.FindAsync(snapshot, cancellation.Token, progress);
            if (_closed || cancellation.IsCancellationRequested || _explorer.CurrentGeneration != generation) return;
            _result = result;
            ShowGroups();
            if (result.Issues.Count > 0)
                ShowNotice("Some files could not be compared", string.Join("\n", result.Issues.Take(3).Select(i => i.Path + ": " + i.Message)));
        }
        catch (OperationCanceledException) { if (!_closed) StatusText.Text = "Comparison cancelled. Choose Find duplicates to try again."; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (!_closed) ShowNotice("Could not compare files", ex.Message); }
        finally
        {
            if (ReferenceEquals(_cancellation, cancellation)) _cancellation = null;
            _busy = false;
            if (!_closed)
            {
                Progress.IsIndeterminate = false; Progress.Visibility = Visibility.Collapsed;
                UpdateButtons();
                if (!cancellation.IsCancellationRequested) UpdateStatus();
            }
        }
    }

    private void UpdateStatus()
    {
        if (_result is { } result)
        {
            string scope = result.Scan.State == ExplorerState.Scanning ? "Snapshot taken during the scan; run again for newer files." :
                result.Scan.State is ExplorerState.Cancelled or ExplorerState.Failed ? "Partial Disk Usage scan." : "Latest Disk Usage scan.";
            StatusText.Text = $"{result.HashedFiles:N0} files hashed · {result.SkippedFiles:N0} skipped · {scope}";
            if (_frame?.Totals?.Errors > 0) StatusText.Text += " The scan has errors; results may be incomplete.";
        }
        else
        {
            StatusText.Text = _frame?.State is null or ExplorerState.Empty
                ? "No scan yet. Go to Disk Usage and choose Scan."
                : _frame.IsScanning ? "Disk Usage is scanning. Find duplicates compares the files found so far."
                : "Choose Find duplicates to compare the latest Disk Usage scan.";
            EmptyDescription.Text = PendingDescription;
        }
    }

    private string PendingDescription => _frame?.State is null or ExplorerState.Empty
        ? "Start a scan from Disk Usage, then return here to find duplicates."
        : _busy ? "Comparing files with matching sizes…" : "Choose Find duplicates to compare files from this scan.";

    private void ShowGroups()
    {
        if (GroupsList is null) return; // XAML selection can fire during construction.
        bool links = GroupKind.SelectedIndex == 1;
        var groups = links ? _result?.HardLinks : _result?.Copies;
        GroupsList.ItemsSource = groups;
        FilesList.ItemsSource = null;
        GroupDescription.Text = "Select a group to review its files.";
        ResultCount.Text = _result is null ? "No results yet" : $"{_result.Copies.Count:N0} duplicate groups · {_result.HardLinks.Count:N0} hard-link groups";
        EmptyState.Visibility = groups is { Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
        EmptyDescription.Text = _result is null ? PendingDescription :
            links ? "No hard links were found in this scan." : "No matching copies were found among the files that could be compared.";
        if (groups is { Count: > 0 }) GroupsList.SelectedIndex = 0;
        UpdateButtons();
    }

    private void Kind_Changed(object sender, SelectionChangedEventArgs e) => ShowGroups();
    private void Group_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (FilesList is null) return;
        var group = GroupsList.SelectedItem as DuplicateGroup;
        FilesList.ItemsSource = group?.Files;
        GroupDescription.Text = group?.Kind == DuplicateGroupKind.HardLinks
            ? "Hard links share one file's storage. Recycling one name does not reclaim its data while another name remains. Other names may exist outside this scan."
            : "These distinct file identities have matching size and SHA-256 content. Select one file to review or recycle.";
        UpdateButtons();
    }
    private void File_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void UpdateButtons()
    {
        if (FindButton is null || RecycleButton is null) return;
        bool selected = !_busy && !_acting && !_closed && FilesList.SelectedItem is DuplicateFile &&
            _result?.Scan.Generation == _explorer?.CurrentGeneration;
        RevealButton.IsEnabled = LocationButton.IsEnabled = RecycleButton.IsEnabled = selected;
        FindButton.IsEnabled = !_busy && !_acting && !_closed && _frame is { State: not ExplorerState.Empty };
        CancelButton.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = _cancellation?.IsCancellationRequested == false;
        SelectedPath.Text = (FilesList.SelectedItem as DuplicateFile)?.Path ?? "";
    }
    private void DiskUsage_Click(object sender, RoutedEventArgs e) => _showDiskUsage();
    private void Cancel_Click(object sender, RoutedEventArgs e) { _cancellation?.Cancel(); UpdateButtons(); }

    private async void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (FilesList.SelectedItem is not DuplicateFile file || _result is not { } result || _acting) return;
        _acting = true; UpdateButtons();
        try
        {
            if (await _explorer.RevealFileAsync(result.Scan.Generation, file.Node.Id)) _showDiskUsage();
            else ShowNotice("Scan changed", "Run Find duplicates again to reveal a file in the current scan.");
        }
        finally { _acting = false; UpdateButtons(); }
    }
    private async void Location_Click(object sender, RoutedEventArgs e)
    {
        if (FilesList.SelectedItem is not DuplicateFile file || _acting) return;
        _acting = true; UpdateButtons();
        try
        {
            string? folder = Path.GetDirectoryName(file.Path);
            if (folder is null || !await Task.Run(() => Directory.Exists(folder))) throw new IOException("The containing folder is no longer available.");
            if (_closed) return;
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true };
            start.ArgumentList.Add(folder);
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ShowNotice("Could not open location", ex.Message); }
        finally { _acting = false; UpdateButtons(); }
    }
    private async void Recycle_Click(object sender, RoutedEventArgs e)
    {
        if (FilesList.SelectedItem is not DuplicateFile file || _result is not { } result || _acting) return;
        _acting = true; UpdateButtons();
        bool refresh = false;
        try
        {
            var risk = new DeleteRiskClassifier().Classify(file.Path);
            var content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = file.Path +
                "\n\nSend this one file name to the Windows Recycle Bin? Matching content alone does not mean a file is unnecessary." +
                (GroupsList.SelectedItem is DuplicateGroup { Kind: DuplicateGroupKind.HardLinks } || file.HasHardLinks
                    ? "\n\nThis file has hard links. Other names remain and its storage may not be freed." : "") +
                (risk.Level == DeleteRiskLevel.None ? "" : "\n\n" + risk.Message) };
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Send to Recycle Bin?", Content = content,
                PrimaryButtonText = "Send to Recycle Bin", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed) return;
            if (result.Scan.Generation != _explorer.CurrentGeneration) throw new IOException("The Disk Usage scan changed. Review the latest results first.");
            await WindowsRecycleBin.RecycleAsync(file.Node, Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId));
            if (_closed) return;
            if (result.Scan.Generation == _explorer.CurrentGeneration) _recycledNodes.Add(file.Node.Id);
            _result = null; ShowGroups();
            refresh = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { if (!_closed) ShowNotice("File was not recycled", ex.Message); }
        finally { _acting = false; UpdateButtons(); }
        if (refresh)
        {
            _analysis = AnalyzeAsync(); await _analysis;
            if (!_closed) ShowNotice("Sent to Recycle Bin", "Duplicate results were checked again. Run a new Disk Usage scan to update its tree and totals.", InfoBarSeverity.Success);
        }
    }
    private void ShowNotice(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Warning)
    { if (_closed) return; Notice.Title = title; Notice.Message = message; Notice.Severity = severity; Notice.IsOpen = true; }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        _explorer.FrameChanged -= ApplyFrame;
        _cancellation?.Cancel();
        await _analysis;
    }
}
