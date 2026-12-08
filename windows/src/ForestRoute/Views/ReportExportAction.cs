using ForestRoute.Core.Exporting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace ForestRoute.Views;

/// <summary>Shared export menu, picker and worker lifecycle for all report pages.</summary>
internal sealed class ReportExportAction : IAsyncDisposable
{
    private readonly Button _button;
    private readonly InfoBar _notice;
    private readonly Func<CancellationToken, Task<ExportReport?>> _capture;
    private readonly CancellationTokenSource _lifetime = new();
    private Task _operation = Task.CompletedTask;
    private bool _available, _busy, _closed;

    public ReportExportAction(Button button, InfoBar notice, Func<CancellationToken, Task<ExportReport?>> capture)
    {
        _button = button; _notice = notice; _capture = capture;
        var menu = new MenuFlyout();
        foreach (var format in Enum.GetValues<ExportFormat>())
        {
            var item = new MenuFlyoutItem { Text = format.ToString().ToUpperInvariant() + (format is ExportFormat.Html or ExportFormat.Pdf ? " report" : " export") };
            item.Click += (_, _) => { if (!_closed && !_busy) _operation = ExportAsync(format); };
            menu.Items.Add(item);
        }
        button.Flyout = menu;
        SetAvailable(false);
    }

    public void SetAvailable(bool available)
    {
        _available = available;
        if (_closed) return;
        _button.IsEnabled = available && !_busy;
        ToolTipService.SetToolTip(_button, available ? "Export a snapshot of this view as CSV, JSON, HTML or PDF." : "Scan a folder or select comparison snapshots first.");
    }

    private async Task ExportAsync(ExportFormat format)
    {
        _busy = true; SetAvailable(_available);
        Show("Preparing export", "Capturing the current results...", InfoBarSeverity.Informational);
        try
        {
            // Capture before opening the picker so a running scan or new scan cannot mix data.
            var report = await _capture(_lifetime.Token);
            if (_closed) return;
            if (report is null) throw new InvalidOperationException("No scan results are available, or the scan changed. Scan a folder and try Export again.");
            string extension = "." + format.ToString().ToLowerInvariant();
            var picker = new FileSavePicker(_button.XamlRoot.ContentIslandEnvironment.AppWindowId)
            {
                SuggestedFileName = $"ForestRoute-{report.Title.Replace(' ', '-')}-{DateTime.Now:yyyyMMdd-HHmmss}",
                DefaultFileExtension = extension, CommitButtonText = "Export",
            };
            picker.FileTypeChoices.Add(format.ToString().ToUpperInvariant(), new List<string> { extension });
            var file = await picker.PickSaveFileAsync();
            if (_closed) return;
            if (file is null) { _notice.IsOpen = false; return; }
            Show("Exporting", "Writing the captured results...", InfoBarSeverity.Informational);
            await Task.Run(() => ReportExporter.SaveAsync(file.Path, report, format, _lifetime.Token));
            Show("Export saved", file.Path, InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { Show("Export could not finish", ex.Message, InfoBarSeverity.Error); }
        finally { _busy = false; SetAvailable(_available); }
    }

    private void Show(string title, string message, InfoBarSeverity severity)
    {
        if (_closed) return;
        _notice.Title = title; _notice.Message = message; _notice.Severity = severity; _notice.IsOpen = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true; _lifetime.Cancel();
        await _operation;
        _lifetime.Dispose();
    }
}
