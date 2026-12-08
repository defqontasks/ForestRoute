using System.ComponentModel;
using ForestRoute.Core.Cleanups;
using ForestRoute.Core.Exploration;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Views;

public sealed partial class QuickCleanupsPage : Page, IAsyncDisposable
{
    private readonly WindowsCleanupService _service = new();
    private IReadOnlyList<CleanupTileViewModel> _tiles = [];
    private CancellationTokenSource? _cancellation;
    private Task _work = Task.CompletedTask;
    private ContentDialog? _dialog;
    private bool _busy, _closed;

    public QuickCleanupsPage()
    {
        InitializeComponent();
        SetPreviews([]);
    }

    private void SetPreviews(IReadOnlyList<CleanupPreview> previews)
    {
        _tiles = _service.Targets.Select(target => new CleanupTileViewModel(target,
            previews.FirstOrDefault(preview => preview.Target.Kind == target.Kind), UpdateButtons)).ToArray();
        Tiles.ItemsSource = _tiles;
        UpdateButtons();
    }

    private async void Inspect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        _work = InspectAsync();
        await _work;
    }

    private async Task InspectAsync()
    {
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true); SetPreviews([]); Notice.IsOpen = false;
        List<CleanupPreview> previews = [];
        try
        {
            foreach (var target in _service.Targets)
            {
                StatusText.Text = $"Inspecting {target.Title}… Nothing is being changed.";
                previews.Add(await _service.InspectAsync(target, cancellation.Token));
                cancellation.Token.ThrowIfCancellationRequested();
                if (_closed) return;
            }
            SetPreviews(previews);
            StatusText.Text = $"Inspected at {DateTime.Now:t}. Select the tiles you want to clean. Sizes are logical bytes, not reclaimed space.";
        }
        catch (OperationCanceledException)
        { if (!_closed) StatusText.Text = "Inspection cancelled. Inspect again to prepare a complete preview."; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closed) StatusText.Text = "Inspection failed. Inspect again to prepare a complete preview.";
            ShowNotice("Inspection could not finish", ex.Message);
        }
        finally { _cancellation = null; if (!_closed) SetBusy(false); }
    }

    private async void Review_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed || sender is not Button { Tag: CleanupTileViewModel { Preview: { } preview } }) return;
        SetBusy(true);
        try
        {
            // ListView virtualizes the full preview, including large targets; no paths are truncated out of the plan.
            var list = new ListView
            {
                ItemsSource = preview.Files.Select(file => $"{SizeText.Format(file.LogicalSize)}   {file.Path}").ToArray(),
                ItemTemplate = (DataTemplate)Resources["PreviewFileTemplate"],
                SelectionMode = ListViewSelectionMode.None, MaxHeight = 360,
            };
            AutomationProperties.SetName(list, "Exact files proposed for recycling");
            _dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = $"{preview.Target.Title}: {preview.Files.Count:N0} files",
                Content = new StackPanel { Spacing = 12, Children =
                {
                    new TextBlock { Text = preview.Target.RiskNote, TextWrapping = TextWrapping.Wrap }, list,
                    new TextBlock { Text = "Only these file names are proposed. New or changed files are not added during cleanup.", TextWrapping = TextWrapping.Wrap }
                } }, CloseButtonText = "Close", DefaultButton = ContentDialogButton.Close,
            };
            await _dialog.ShowAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ShowNotice("Could not show preview", ex.Message); }
        finally { _dialog = null; if (!_closed) SetBusy(false); }
    }

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        var selected = _tiles.Where(tile => tile.Selected && tile.CanSelect).Select(tile => tile.Preview!).ToArray();
        if (selected.Length == 0) return;
        _work = CleanAsync(selected);
        await _work;
    }

    private async Task CleanAsync(CleanupPreview[] selected)
    {
        SetBusy(true);
        bool attempted = false;
        try
        {
            string detail = string.Join("\n\n", selected.Select(preview =>
                $"{preview.Target.Title}: {preview.Files.Count:N0} files · {preview.SizeText}\n{preview.Target.Root}\n{preview.Target.RiskNote}"));
            _dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = "Send selected files to Recycle Bin?",
                Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = detail +
                    "\n\nClose apps and installers first. Only the inspected file names will be recycled. Changed, busy or inaccessible files will be skipped. Folders stay in place.\n\nYou can restore files from the Recycle Bin. Disk space is not freed while they remain there. The bin will not be emptied." },
                PrimaryButtonText = "Send to Recycle Bin", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
            };
            var confirmation = await _dialog.ShowAsync();
            _dialog = null;
            if (confirmation != ContentDialogResult.Primary || _closed) return;
            using var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            CancelButton.IsEnabled = true;
            attempted = true;
            IntPtr owner = Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
            var progress = new Progress<string>(path =>
            { if (!_closed && ReferenceEquals(_cancellation, cancellation)) StatusText.Text = "Recycling: " + path; });
            // Access validation and Shell calls stay off the UI thread.
            var outcome = await Task.Run(() => CleanupExecutor.ExecuteAsync(selected, true,
                (file, cutoff) => WindowsCleanupService.RecycleAsync(file, cutoff, owner), cancellation.Token, progress));
            if (_closed) return;
            StatusText.Text = $"{outcome.Recycled:N0} files sent to Recycle Bin; {outcome.Failures.Count:N0} failed/skipped; {outcome.Remaining:N0} not attempted." +
                (outcome.Cancelled ? " Cleanup cancelled." : "") + " Inspect sizes again before another cleanup. Rescan Disk Usage to refresh its totals.";
            ShowNotice(outcome.Failures.Count == 0 ? "Cleanup finished" : "Some files could not be recycled",
                outcome.Failures.Count == 0 ? "Files in the Recycle Bin can be restored. No permanent deletion was requested." :
                string.Join("\n", outcome.Failures.Take(3).Select(failure => failure.Path + ": " + failure.Message)) +
                (outcome.Failures.Count > 3 ? $"\n{outcome.Failures.Count - 3:N0} more failures. Inspect again to review remaining files." : ""),
                outcome.Failures.Count == 0 && !outcome.Cancelled ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ShowNotice("Cleanup could not finish", ex.Message); }
        finally
        {
            _dialog = null; _cancellation = null;
            if (!_closed) { if (attempted) SetPreviews([]); SetBusy(false); }
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel(); CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelling after the current file operation…";
    }

    private void SetBusy(bool busy) { _busy = busy; UpdateButtons(); }
    private void UpdateButtons()
    {
        InspectButton.IsEnabled = Tiles.IsEnabled = !_busy && !_closed;
        CancelButton.IsEnabled = _busy && _cancellation is not null && !_cancellation.IsCancellationRequested;
        WorkProgress.IsActive = _busy;
        WorkProgress.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        var selected = _tiles.Where(tile => tile.Selected && tile.CanSelect).ToArray();
        SelectionText.Text = $"{selected.Length} tiles selected · {selected.Sum(tile => tile.Preview!.Files.Count):N0} files · " +
            SizeText.Format(selected.Sum(tile => tile.Preview!.Bytes ?? 0));
        CleanButton.IsEnabled = !_busy && !_closed && selected.Length > 0;
    }

    private void ShowNotice(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Warning)
    { if (!_closed) { Notice.Title = title; Notice.Message = message; Notice.Severity = severity; Notice.IsOpen = true; } }

    public async ValueTask DisposeAsync()
    {
        _closed = true; _cancellation?.Cancel(); _dialog?.Hide();
        await _work;
    }
}

public sealed class CleanupTileViewModel(CleanupTarget target, CleanupPreview? preview, Action changed) : INotifyPropertyChanged
{
    private bool _selected;
    public CleanupTarget Target { get; } = target;
    public CleanupPreview? Preview { get; } = preview;
    public bool CanSelect => Preview?.CanClean == true;
    public string Location => Target.Root ?? (Target.IsReadOnly ? "Current user's Recycle Bin · read-only" : "Location unavailable");
    public string Size => Preview?.SizeText ?? "Not inspected";
    public string SizeLabel => Target.IsReadOnly ? "Already in bin · empty in Privacy > Advanced" : "Eligible logical size";
    public string Coverage => Preview is null ? "Inspect sizes to check this location." :
        (Preview.Available ? Preview.Summary : "Unavailable; this tile cannot be selected.") +
        (Preview.Issues.Count == 0 ? "" : "\n" + string.Join("\n", Preview.Issues));
    public bool Selected
    {
        get => _selected;
        set { _selected = value && CanSelect; PropertyChanged?.Invoke(this, new(nameof(Selected))); changed(); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
