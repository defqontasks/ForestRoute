using System.ComponentModel;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Privacy;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ForestRoute.Views;

public sealed partial class PrivacyPage : Page, IAsyncDisposable
{
    private readonly IPrivacyBackend _backend;
    private readonly PrivacyActions _actions;
    private PrivacySnapshot _snapshot = PrivacySnapshot.Empty;
    private PrivacySelection _selection;
    private IReadOnlyList<PrivacyRowViewModel> _rows = [];
    private CancellationTokenSource? _cancellation;
    private ContentDialog? _dialog;
    private Task _work = Task.CompletedTask;
    private bool _busy, _closed, _active = true, _previewed;

    public PrivacyPage() : this(new WindowsPrivacyBackend()) { }
    internal PrivacyPage(IPrivacyBackend backend)
    {
        _backend = backend; _actions = new(backend); _selection = new(_snapshot);
        InitializeComponent();
        Header.ModeChanged += (_, _) => { ApplyMode(); ContentScroll.ChangeView(null, 0, null, true); };
        SizeChanged += (_, _) => ApplyLayout();
        Render(PrivacySnapshot.Empty); ApplyMode();
    }
    public void SetActive(bool active)
    {
        _active = active;
        if (!active) { _cancellation?.Cancel(); _dialog?.Hide(); }
        UpdateButtons();
    }
    private void ApplyMode()
    {
        BasicCards.Visibility = Header.IsAdvanced ? Visibility.Collapsed : Visibility.Visible;
        AdvancedTable.Visibility = WindowsActions.Visibility = Header.IsAdvanced ? Visibility.Visible : Visibility.Collapsed;
        IssuesCard.Visibility = Header.IsAdvanced && _snapshot.Issues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Hero.MinHeight = Header.IsAdvanced ? 104 : 160;
        Hero.Padding = new Thickness(Header.IsAdvanced ? 18 : 24);
        HeroWatermark.FontSize = Header.IsAdvanced ? 50 : 100;
        HeroWatermark.Height = Header.IsAdvanced ? 56 : 112;
        HeroIcon.Width = HeroIcon.Height = Header.IsAdvanced ? 50 : 72;
        TotalSize.FontSize = Header.IsAdvanced ? 30 : 38;
        ApplyLayout();
    }
    private void ApplyLayout()
    {
        bool narrow = ActualWidth < 850;
        BasicCards.ColumnDefinitions.Clear(); BasicCards.RowDefinitions.Clear();
        BasicCards.ColumnDefinitions.Add(new ColumnDefinition());
        if (!narrow) BasicCards.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < BasicCards.Children.Count; i++)
        {
            BasicCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow((FrameworkElement)BasicCards.Children[i], narrow ? i : i / 2);
            Grid.SetColumn((FrameworkElement)BasicCards.Children[i], narrow ? 0 : i % 2);
            Grid.SetColumnSpan((FrameworkElement)BasicCards.Children[i], !narrow && i == 2 ? 2 : 1);
        }
        WindowsActions.ColumnDefinitions.Clear(); WindowsActions.RowDefinitions.Clear();
        WindowsActions.ColumnDefinitions.Add(new ColumnDefinition());
        WindowsActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (narrow) WindowsActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        else WindowsActions.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(BinCard, narrow ? 0 : 1); Grid.SetRow(BinCard, narrow ? 1 : 0);
    }
    internal void Render(PrivacySnapshot snapshot)
    {
        _snapshot = snapshot; _selection = new(snapshot);
        _rows = snapshot.Rows.Select(row => new PrivacyRowViewModel(row, _selection, UpdateButtons)).ToArray();
        TableRows.ItemsSource = _rows; BasicCards.Children.Clear();
        foreach (var group in _rows.GroupBy(row => row.Browser))
        {
            var first = group.First();
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
            {
                new Border { Width = 32, Height = 32, CornerRadius = new(8), Background = first.BadgeBrush,
                    Child = new TextBlock { Text = first.Initial, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } },
                new TextBlock { Text = first.Browser, Style = (Style)Resources["PrivacyTitle"], VerticalAlignment = VerticalAlignment.Center }
            } };
            string status = group.All(row => row.Row.Availability == PrivacyAvailability.Available) && group.Any(row => row.Row.Files.Count > 0)
                ? "Standard local profiles" : group.FirstOrDefault(row => row.Row.Availability != PrivacyAvailability.Available)?.Note ?? first.Note;
            var stack = new StackPanel { Spacing = 12, Children = { title,
                new TextBlock { Text = status, Style = (Style)Resources["PrivacyCaption"] },
                new ItemsControl { ItemsSource = group.ToArray(), ItemTemplate = (DataTemplate)Resources["BasicPrivacyRow"] } } };
            if (first.Row.BrowserId == "firefox") stack.Children.Add(new TextBlock
            { Text = "Firefox history shares a database with bookmarks. Its size includes both; clear history locally in Firefox with Ctrl+Shift+Delete. History is preview-only here.", Style = (Style)Resources["PrivacyCaption"] });
            BasicCards.Children.Add(new Border { Style = (Style)Resources["PrivacyCard"], Child = stack });
        }
        bool measured = snapshot.Rows.Any(row => row.Bytes is not null);
        bool partial = snapshot.Issues.Count > 0;
        TotalSize.Text = measured ? SizeText.Format(snapshot.Rows.Sum(row => row.Bytes ?? 0)) + (partial ? " measured" : "")
            : _previewed ? "No data available" : "Ready to preview";
        TotalDetail.Text = measured
            ? $"{snapshot.Rows.Where(row => row.Files.Count > 0).Select(row => row.BrowserId).Distinct().Count()} browsers · {snapshot.Rows.Sum(row => row.Files.Count):N0} local files" + (partial ? " · incomplete preview" : " · logical size")
            : "Edge, Chrome and Firefox · local files only";
        BinSummary.Text = snapshot.RecycleBin.Summary;
        IssuesText.Text = string.Join("\n\n", snapshot.Issues.Select(issue => issue.Path + "\n" + issue.Message));
        AvailabilityText.Text = string.Join("\n", snapshot.Rows.GroupBy(row => row.BrowserId)
            .Where(group => group.All(row => row.Files.Count == 0)).Select(group => group.First().Browser + ": " + group.First().Note));
        AvailabilityText.Visibility = AvailabilityText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyMode(); UpdateButtons();
    }
    private async void Preview_Click(object sender, RoutedEventArgs e) => await PreviewAsync();
    internal Task PreviewAsync()
    {
        if (_busy || _closed || !_active) return Task.CompletedTask;
        _work = RunPreviewAsync(); return _work;
    }
    private async Task RunPreviewAsync()
    {
        using var cancellation = new CancellationTokenSource(); _cancellation = cancellation;
        _busy = true; _previewed = false; Render(PrivacySnapshot.Empty); Notice.IsOpen = false;
        StatusText.Text = "Checking browser data… Metadata only; no browsing content is read.";
        try
        {
            var snapshot = await _backend.PreviewAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closed) return;
            _previewed = true; Render(snapshot);
            StatusText.Text = snapshot.Rows.All(row => row.Files.Count == 0)
                ? "No supported browser cache or history files were found. Review browser status below."
                : $"Previewed at {DateTime.Now:t}. " + (snapshot.Issues.Count > 0 ? "Some locations could not be read; affected rows cannot be cleaned." : "Select the rows you want to clean.");
        }
        catch (OperationCanceledException) { if (!_closed) StatusText.Text = "Preview stopped. No files changed. Preview again to prepare a complete selection."; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (!_closed) { StatusText.Text = "Preview could not finish."; ShowNotice("Preview unavailable", ex.Message); } }
        finally { _cancellation = null; _busy = false; if (!_closed) UpdateButtons(); }
    }
    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel(); StopButton.IsEnabled = false;
        StatusText.Text = "Stopping after the current local operation…";
    }
    private async void Clean_Click(object sender, RoutedEventArgs e) => await RunActionAsync((token, owner) => _actions.CleanAsync(_selection, ConfirmAsync, owner, token), true);
    private async void Recent_Click(object sender, RoutedEventArgs e) => await RunActionAsync((token, _) => _actions.ClearRecentAsync(ConfirmAsync, token), false);
    private async void EmptyBin_Click(object sender, RoutedEventArgs e) => await RunActionAsync((token, owner) => _actions.EmptyBinAsync(ConfirmAsync, owner, token), false);
    private Task RunActionAsync(Func<CancellationToken, nint, Task<PrivacyActionResult>> action, bool browser)
    {
        if (_busy || _closed || !_active) return Task.CompletedTask;
        _work = ExecuteActionAsync(action, browser); return _work;
    }
    private async Task ExecuteActionAsync(Func<CancellationToken, nint, Task<PrivacyActionResult>> action, bool browser)
    {
        using var cancellation = new CancellationTokenSource(); _cancellation = cancellation; _busy = true; UpdateButtons();
        try
        {
            nint owner = Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
            var result = await action(cancellation.Token, owner);
            if (_closed) return;
            if (result.Attempted && browser) { _previewed = false; Render(PrivacySnapshot.Empty); }
            if (result.Attempted && !browser) BinSummary.Text = "Refresh to read the current Recycle Bin size.";
            StatusText.Text = result.Message;
            if (result.Failed > 0) ShowNotice("Some files could not be recycled", string.Join("\n", result.Issues ?? []));
        }
        catch (OperationCanceledException) { if (!_closed) StatusText.Text = "Cancelled. No further operations were requested."; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closed) { _previewed = false; Render(PrivacySnapshot.Empty); ShowNotice("Cleanup could not finish", ex.Message + " Refresh to review the current state."); }
        }
        finally { _dialog = null; _cancellation = null; _busy = false; if (!_closed) UpdateButtons(); }
    }
    internal async Task<bool> ConfirmAsync(PrivacyConfirmation confirmation)
    {
        if (!_active || _closed || _cancellation?.IsCancellationRequested == true) return false;
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = confirmation.Description, TextWrapping = TextWrapping.Wrap });
        if (confirmation.Files is { Count: > 0 } files)
        {
            var list = new ListView { ItemsSource = files, SelectionMode = ListViewSelectionMode.None, MaxHeight = 180 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, "Exact previewed files to recycle");
            panel.Children.Add(list);
        }
        _dialog = new ContentDialog { XamlRoot = XamlRoot, Title = confirmation.Title,
            Content = new ScrollViewer { Content = panel, MaxHeight = 480, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            Background = (Brush)Application.Current.Resources["ForestSurface"],
            PrimaryButtonStyle = (Style)Application.Current.Resources["ForestButton"],
            CloseButtonStyle = (Style)Application.Current.Resources["ForestScanButton"],
            PrimaryButtonText = confirmation.AcceptText, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        StopButton.IsEnabled = false;
        var result = await _dialog.ShowAsync(); _dialog = null;
        bool accepted = result == ContentDialogResult.Primary && _active && !_closed && _cancellation?.IsCancellationRequested != true;
        if (accepted) StatusText.Text = confirmation.Kind == PrivacyConfirmationKind.EmptyRecycleBin
            ? "Awaiting permanent-deletion confirmation…" : "Cleaning only the confirmed items…";
        UpdateButtons(); return accepted;
    }
    private void UpdateButtons()
    {
        if (PreviewButton is null) return;
        bool ready = !_busy && !_closed && _active;
        PreviewButton.IsEnabled = RecentButton.IsEnabled = EmptyBinButton.IsEnabled = ready;
        PreviewButton.Content = _previewed ? "Refresh" : "Preview Privacy Cleanup";
        BasicPanel.IsEnabled = TableRows.IsEnabled = Header.IsEnabled = ready;
        StopButton.IsEnabled = _busy && _cancellation is { IsCancellationRequested: false } && _dialog is null;
        Progress.IsActive = _busy; Progress.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        var selected = _selection.Selected;
        int files = selected.Sum(row => row.Files.Count);
        SelectionText.Text = $"{files:N0} {(files == 1 ? "file" : "files")} selected · {SizeText.Format(selected.Sum(row => row.Bytes ?? 0))}";
        TableSelection.Text = selected.Count == 0 ? "No items selected" : $"{selected.Count} {(selected.Count == 1 ? "row" : "rows")} selected";
        CleanButton.IsEnabled = ready && selected.Count > 0;
    }
    private void ShowNotice(string title, string message)
    { Notice.Title = title; Notice.Message = message; Notice.Severity = InfoBarSeverity.Warning; Notice.IsOpen = true; }
    public async ValueTask DisposeAsync()
    { _closed = true; _active = false; _cancellation?.Cancel(); _dialog?.Hide(); await _work; }
}

public sealed class PrivacyRowViewModel(BrowserPrivacyRow row, PrivacySelection selection, Action changed) : INotifyPropertyChanged
{
    public BrowserPrivacyRow Row => row;
    public string Browser => row.Browser;
    public string Kind => row.Kind.ToString();
    public string Size => row.Size + (row.Availability == PrivacyAvailability.Partial && row.Bytes is not null ? " + ?" : "");
    public string Count => row.Count;
    public string Note => row.Note;
    public bool CanSelect => row.CanClean;
    public string AccessibleName => $"{Browser} {Kind}, {Size}, {Count}. {Note}";
    public string Initial => row.BrowserId switch { "edge" => "E", "chrome" => "C", _ => "F" };
    public Brush BadgeBrush => new SolidColorBrush(row.BrowserId switch
    { "edge" => ColorHelper.FromArgb(255, 43, 132, 129), "chrome" => ColorHelper.FromArgb(255, 68, 124, 86), _ => ColorHelper.FromArgb(255, 149, 99, 65) });
    public Brush RowBrush => new SolidColorBrush(row.Kind == PrivacyDataKind.Cache ? ColorHelper.FromArgb(255, 16, 40, 44) : ColorHelper.FromArgb(255, 20, 48, 53));
    public bool Selected
    {
        get => selection.IsSelected(row.Id);
        set { selection.SetSelected(row.Id, value); PropertyChanged?.Invoke(this, new(nameof(Selected))); changed(); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
