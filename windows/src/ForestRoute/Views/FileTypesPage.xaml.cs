using ForestRoute.Core.Exploration;
using ForestRoute.Core.Exporting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Views;

public sealed partial class FileTypesPage : Page, IAsyncDisposable
{
    private readonly ExplorerPage _explorer;
    private readonly ReportExportAction _export;
    private readonly Action _showDiskUsage;
    private readonly DispatcherTimer _filterTimer;
    private ExplorerFrame? _frame;
    private bool _ready, _closed, _applying;

    public FileTypesPage(ExplorerPage explorer, Action showDiskUsage)
    {
        InitializeComponent();
        _explorer = explorer;
        _showDiskUsage = showDiskUsage;
        _export = new(ExportButton, Notice, token => _explorer.GetExportReportAsync(ExportView.FileTypes, token));
        _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); UpdateView(); };
        _explorer.FrameChanged += ApplyFrame;
        _ready = true;
        if (explorer.CurrentFrame is { } frame) ApplyFrame(frame);
    }

    private void ApplyFrame(ExplorerFrame frame)
    {
        if (_closed) return;
        bool newScan = _frame?.Generation != frame.Generation;
        if (newScan || !ReferenceEquals(_frame?.FileTypes, frame.FileTypes))
        {
            string? selected = newScan ? null : (TypesList.SelectedItem as FileTypeRow)?.Extension;
            _applying = true;
            TypesList.ItemsSource = frame.FileTypes;
            TypesList.SelectedItem = frame.FileTypes.FirstOrDefault(row => row.Extension == selected);
            _applying = false;
            ShowExamples(TypesList.SelectedItem as FileTypeRow);
        }
        _frame = frame;
        _export.SetAvailable(frame.Totals?.Nodes > 0 && frame.Generation == _explorer.CurrentGeneration);
        ScanRoot.Text = frame.State == ExplorerState.Empty ? "No Disk Usage scan yet" : frame.Root;
        ToolTipService.SetToolTip(ScanRoot, frame.Root);
        ResultCount.Text = $"{frame.FileTypes.Count:N0} of {frame.TotalFileTypes:N0} types";
        EmptyDescription.Visibility = frame.FileTypes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyDescription.Text = frame.State switch
        {
            ExplorerState.Empty => "Start a scan from Disk Usage to see file types here.",
            _ when frame.TotalFileTypes > 0 => "No types match this filter. Clear or change the filter above.",
            ExplorerState.Scanning => "Waiting for file results from Disk Usage. Types update as the scan runs.",
            ExplorerState.Cancelled or ExplorerState.Failed => "No files were available in this partial scan. Start another scan from Disk Usage.",
            _ => "No eligible files were found. Choose another folder in Disk Usage to scan.",
        };
        ScanProgress.Visibility = frame.IsScanning ? Visibility.Visible : Visibility.Collapsed;
        ScanProgress.IsIndeterminate = frame.IsScanning;
        StatusText.Text = frame.State == ExplorerState.Empty ? "No scan yet. Go to Disk Usage and choose Scan."
            : frame.StateText + (frame.IsScanning ? " · Types update as files arrive." : " · Latest Disk Usage scan.");
        if (frame.Totals?.UnknownIdentities > 0) StatusText.Text += " Files with unknown IDs remain separate.";
        if (frame.Totals?.UnknownSizes > 0) StatusText.Text += " Some sizes on disk are unknown.";
    }

    private void ShowExamples(FileTypeRow? row)
    {
        ExamplesHeading.Text = row is null ? "Example files"
            : $"{row.ExtensionText} · {row.Examples.Count:N0} of {row.Count:N0} example files";
        ToolTipService.SetToolTip(ExamplesHeading, ExamplesHeading.Text);
        ExamplesList.ItemsSource = row?.Examples;
        ExamplesEmpty.Visibility = row is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Type_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_applying) ShowExamples(TypesList.SelectedItem as FileTypeRow);
    }
    private void Type_Click(object sender, ItemClickEventArgs e) => TypesList.SelectedItem = e.ClickedItem;
    private void DiskUsage_Click(object sender, RoutedEventArgs e) => _showDiskUsage();
    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _closed) return;
        _filterTimer.Stop();
        _filterTimer.Start();
    }
    private void Sort_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _closed) return;
        _filterTimer.Stop();
        UpdateView();
    }
    private void UpdateView()
    {
        if (!_closed) _explorer.SetFileTypesView(FilterInput.Text, (FileTypeSort)SortInput.SelectedIndex,
            DirectionInput.SelectedIndex == 1);
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        _filterTimer.Stop();
        _explorer.FrameChanged -= ApplyFrame;
        await _export.DisposeAsync();
    }
}
