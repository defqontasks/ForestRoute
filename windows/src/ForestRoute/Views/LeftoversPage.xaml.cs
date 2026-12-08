using ForestRoute.Core.Exploration;
using ForestRoute.Core.Leftovers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Views;

public sealed partial class LeftoversPage : Page, IAsyncDisposable
{
    private readonly LeftoverScanner _scanner = new(new WindowsUninstallRegistry(),
        new WindowsLeftoverFileSystem(), WindowsLeftoverRoots.Create());
    private readonly DeleteRiskClassifier _risk = new();
    private IReadOnlyList<LeftoverCandidate> _candidates = [];
    private CancellationTokenSource? _cancellation;
    private Task<LeftoverScanResult>? _worker;
    private bool _closed, _hasCompletedScan;

    public LeftoversPage() => InitializeComponent();

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null || _closed) return;
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        _hasCompletedScan = false;
        _candidates = [];
        ApplyFilter();
        SelectionDetails.Visibility = WarningsPanel.Visibility = Visibility.Collapsed;
        SetBusy(true);
        EmptyHeading.Text = "Checking for possible leftovers…";
        EmptyDescription.Text = "Comparing folders with installed apps. Nothing will be changed.";
        StatusText.Text = "Reading uninstall entries…";
        var progress = new Progress<LeftoverProgress>(value =>
        {
            if (!_closed && ReferenceEquals(_cancellation, cancellation))
                StatusText.Text = $"Checking {value.Location} · {value.FoldersChecked:N0} folders inspected";
        });
        try
        {
            _worker = Task.Run(() => _scanner.Scan(cancellation.Token, progress), cancellation.Token);
            var result = await _worker;
            if (_closed) return;
            _hasCompletedScan = result.InventoryComplete;
            _candidates = result.Candidates;
            StatusText.Text = $"{result.Candidates.Count:N0} possible leftovers · {result.InstalledEntries:N0} uninstall entries · {result.FoldersChecked:N0} folders inspected";
            WarningsText.Text = string.Join(Environment.NewLine + Environment.NewLine, result.Warnings);
            WarningsPanel.Visibility = result.Warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ApplyFilter();
            if (!result.InventoryComplete)
            {
                StatusText.Text = "Scan incomplete · suggestions withheld";
                EmptyHeading.Text = "Could not check every required location";
                EmptyDescription.Text = "Review scan coverage below and retry when the locations are available.";
            }
        }
        catch (OperationCanceledException)
        {
            if (_closed) return;
            StatusText.Text = "Scan cancelled · no partial suggestions shown";
            EmptyHeading.Text = "Scan cancelled";
            EmptyDescription.Text = "Start another scan when you are ready. Nothing was changed.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_closed) return;
            StatusText.Text = "Scan could not finish";
            EmptyHeading.Text = "Unable to scan";
            EmptyDescription.Text = "No suggestions are shown because the check did not finish.";
            WarningsText.Text = ex.Message;
            WarningsPanel.Visibility = Visibility.Visible;
        }
        finally
        {
            _cancellation = null;
            _worker = null;
            if (!_closed) SetBusy(false);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelling…";
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (ResultsList is not null) ApplyFilter();
    }

    private void ApplyFilter()
    {
        string query = SearchBox.Text.Trim();
        var visible = _candidates.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        ResultsList.ItemsSource = visible;
        EmptyState.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHeading.Text = _candidates.Count == 0 ? "No likely leftovers found" : "No matching folders";
        EmptyDescription.Text = _candidates.Count == 0
            ? "The conservative checks found no suggestions. This does not prove there are no leftovers."
            : "Try another name or path, or clear the filter.";
    }

    private void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsList.SelectedItem is not LeftoverCandidate candidate)
        {
            SelectionDetails.Visibility = Visibility.Collapsed;
            return;
        }
        SelectedPath.Text = candidate.Path;
        var risk = _risk.Classify(candidate.Path);
        RiskText.Text = risk.Level == DeleteRiskLevel.None
            ? "Retained settings or data may still be needed by an app. A possible leftover is not a safe-to-delete verdict."
            : risk.Message;
        SelectionDetails.Visibility = Visibility.Visible;
    }

    private void SetBusy(bool busy)
    {
        ScanButton.IsEnabled = !busy;
        SearchBox.IsEnabled = !busy && _hasCompletedScan;
        CancelButton.IsEnabled = busy;
        ScanProgress.IsActive = busy;
        ScanProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        _cancellation?.Cancel();
        if (_worker is { } worker)
        {
            try { await worker; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* The closing page has no UI to report to. */ }
        }
    }
}
