using System.Diagnostics;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Exporting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Views;

public sealed partial class LargestFilesPage : Page, IAsyncDisposable
{
    private readonly ExplorerPage _explorer;
    private readonly ReportExportAction _export;
    private readonly Action _showDiskUsage;
    private ExplorerFrame? _frame;
    private bool _opening, _closed;

    public LargestFilesPage(ExplorerPage explorer, Action showDiskUsage)
    {
        InitializeComponent();
        _explorer = explorer;
        _showDiskUsage = showDiskUsage;
        _export = new(ExportButton, Notice, token => _explorer.GetExportReportAsync(ExportView.LargestFiles, token));
        _explorer.FrameChanged += ApplyFrame;
        if (explorer.CurrentFrame is { } frame) ApplyFrame(frame);
    }

    private void ApplyFrame(ExplorerFrame frame)
    {
        if (_closed) return;
        if (_frame is null || _frame.Generation != frame.Generation ||
            !_frame.LargestFiles.SequenceEqual(frame.LargestFiles))
            FilesList.ItemsSource = frame.LargestFiles;
        _frame = frame;
        _export.SetAvailable(frame.Totals?.Nodes > 0 && frame.Generation == _explorer.CurrentGeneration);
        ScanRoot.Text = frame.State == ExplorerState.Empty ? "No Disk Usage scan yet" : frame.Root;
        ToolTipService.SetToolTip(ScanRoot, frame.Root);
        ResultCount.Text = $"{frame.LargestFiles.Count:N0} files · top {frame.LargestFilesLimit:N0}";
        EmptyState.Visibility = frame.LargestFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyDescription.Text = frame.State switch
        {
            ExplorerState.Empty => "Start a scan from Disk Usage to see your largest files here.",
            ExplorerState.Scanning => "Waiting for file results from Disk Usage. This list updates as the scan runs.",
            ExplorerState.Cancelled or ExplorerState.Failed => "No files were available in this partial scan. Start another scan from Disk Usage.",
            _ => "No eligible files were found in this scan. Choose another folder in Disk Usage to scan.",
        };
        ScanProgress.Visibility = frame.IsScanning ? Visibility.Visible : Visibility.Collapsed;
        ScanProgress.IsIndeterminate = frame.IsScanning;
        StatusText.Text = frame.State == ExplorerState.Empty
            ? "No scan yet. Go to Disk Usage and choose Scan."
            : frame.StateText + (frame.IsScanning ? " · Ranking updates as files arrive." : " · Latest Disk Usage scan.");
        if (frame.Totals?.UnknownIdentities > 0)
            StatusText.Text += " Files with unknown IDs remain separate.";
        if (frame.Totals?.UnknownSizes > 0)
            StatusText.Text += " Some allocated sizes are unknown.";
    }

    private void DiskUsage_Click(object sender, RoutedEventArgs e) => _showDiskUsage();

    private void ApplyLimit_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(LimitInput.Text, out int value) || value is < 1 or > 10000)
        {
            Notice.Title = "Choose a file count";
            Notice.Message = "Enter a whole number from 1 to 10,000.";
            Notice.IsOpen = true;
            return;
        }
        Notice.IsOpen = false;
        _explorer.SetLargestFilesLimit(value);
    }

    private async void File_Click(object sender, ItemClickEventArgs e)
    {
        if (_opening || _closed || _frame is not { } frame || e.ClickedItem is not LargestFileRow row) return;
        _opening = true;
        Notice.IsOpen = false;
        try
        {
            bool revealed = await _explorer.RevealFileAsync(frame.Generation, row.Id);
            if (_closed) return;
            if (revealed) { _showDiskUsage(); return; }
            string? folder = Path.GetDirectoryName(row.Path);
            if (string.IsNullOrEmpty(folder) || !await Task.Run(() => Directory.Exists(folder)))
                throw new DirectoryNotFoundException("The containing folder is no longer available. Run a new Disk Usage scan.");
            if (_closed) return;
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            { UseShellExecute = true };
            start.ArgumentList.Add(folder);
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_closed) return;
            Notice.Title = "Unable to reveal file";
            Notice.Message = ex.Message;
            Notice.IsOpen = true;
        }
        finally { _opening = false; }
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        _explorer.FrameChanged -= ApplyFrame;
        await _export.DisposeAsync();
    }
}
