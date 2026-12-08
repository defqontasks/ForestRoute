using ForestRoute.Core.Exploration;
using ForestRoute.Core.Permissions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Views;

public sealed partial class FolderAccessDialog : ContentDialog
{
    public FolderAccessDialog(AdministratorStatus status, ExplorerFrame frame)
    {
        InitializeComponent();
        var notice = new FolderAccessNotice(status);
        PrimaryButtonText = notice.CanRestart ? "Restart as administrator" : "";
        AccessStatus.Text = notice.StatusText;
        SummaryText.Text = notice.Summary(frame.PermissionSkippedFolders);
        ExplanationText.Text = notice.Explanation;
        AvailabilityText.Text = notice.Availability;
        RestartText.Text = notice.RestartExplanation;
        RestartText.Visibility = notice.CanRestart ? Visibility.Visible : Visibility.Collapsed;
        SkippedPaths.Text = string.Join("\n", frame.PermissionSkippedPaths);
        PathLimitText.Text = frame.PermissionSkippedFolders > frame.PermissionSkippedPaths.Count
            ? $"Showing the first {frame.PermissionSkippedPaths.Count:N0} skipped paths." : "";
        PathLimitText.Visibility = PathLimitText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        // Start keyboard navigation on the non-elevating action. DefaultButton=None
        // preserves the Forest button styles instead of WinUI's system accent override.
        (GetTemplateChild("CloseButton") as Button)?.Focus(FocusState.Programmatic);
    }
}
