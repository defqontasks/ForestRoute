using System.Diagnostics;
using ForestRoute.Core.Permissions;
using ForestRoute.Core.Startup;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ForestRoute.Views;

public sealed partial class StartupAppsPage : Page, IAsyncDisposable
{
    private readonly Action _openLeftovers;
    private readonly AdministratorAccess _administrator = new();
    private readonly StartupActions _actions = new(new WindowsStartupBackend());
    private readonly CancellationTokenSource _lifetime = new();
    private Inventory<InstalledApp> _apps = new([], []);
    private Inventory<StartupItem> _startup = new([], []), _services = new([], []);
    private bool _ready, _active, _closed, _refreshing, _acting, _appsRead, _startupRead, _servicesRead, _changingLocations;
    private bool ShowingApps => !Header.IsAdvanced || AppsTab.IsChecked == true;
    private bool ShowingServices => Header.IsAdvanced && ServicesTab.IsChecked == true;

    public StartupAppsPage(Action openLeftovers)
    {
        _openLeftovers = openLeftovers;
        InitializeComponent();
        AppSortBox.SelectedIndex = 0;
        StartupTab.IsChecked = true;
        Header.ModeChanged += (_, _) => ApplyMode();
        _ready = true; ApplyMode();
    }

    public void SetActive(bool active)
    {
        _active = active;
        if (active && !_closed) EnsureLoaded();
    }

    private void ApplyMode()
    {
        if (!_ready) return;
        bool apps = ShowingApps;
        AdvancedToolbar.Visibility = Header.IsAdvanced ? Visibility.Visible : Visibility.Collapsed;
        BasicRefreshButton.Visibility = Header.IsAdvanced ? Visibility.Collapsed : Visibility.Visible;
        Tabs.Visibility = Header.IsAdvanced ? Visibility.Visible : Visibility.Collapsed;
        LibraryHero.Visibility = ApplicationsPanel.Visibility = LeftoversPanel.Visibility = apps ? Visibility.Visible : Visibility.Collapsed;
        Summary.Visibility = StartupPanel.Visibility = AdminNote.Visibility = apps ? Visibility.Collapsed : Visibility.Visible;
        StartupTitle.Text = ShowingServices ? "Services" : "Startup Items";
        LocationHeading.Text = ShowingServices ? "Service name" : "Location";
        StartupCaption.Text = ShowingServices
            ? "Status shows Windows start mode and current state. Enable sets Manual; Disable sets Disabled. Neither action starts or stops a service. Unsupported modes and unreadable values are shown as unknown."
            : "Registered means present in a Run key or Startup folder, not currently running. Windows Startup Apps settings and policies may still block launch. Tasks show their enabled setting. Only local logon/startup tasks are included; inaccessible tasks are reported below.";
        UpdateLocations(); ApplyQueries(); EnsureLoaded();
    }

    private void EnsureLoaded()
    {
        if (!_active || _closed || _refreshing || _acting) return;
        if (ShowingApps ? !_appsRead : ShowingServices ? !_servicesRead : !_startupRead) _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_refreshing || _acting || _closed) return;
        _refreshing = true; SetBusy();
        bool apps = ShowingApps, services = ShowingServices;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            if (apps)
            {
                _apps = await Task.Run(() => new WindowsAppRegistry().Read(timeout.Token), timeout.Token);
                _appsRead = true;
            }
            else if (services)
            {
                _services = await Task.Run(() => new WindowsTasksAndServices().ReadServices(timeout.Token), timeout.Token);
                _servicesRead = true;
            }
            else
            {
                var sources = Task.Run(() => new WindowsStartupSources().Read(timeout.Token), timeout.Token);
                var tasks = Task.Run(() => new WindowsTasksAndServices().ReadTasks(timeout.Token), timeout.Token);
                await Task.WhenAll(sources, tasks);
                _startup = new([.. sources.Result.Items, .. tasks.Result.Items], [.. sources.Result.Issues, .. tasks.Result.Issues]);
                _startupRead = true;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closed)
            {
                string issue = "Refresh could not finish. Displayed results may be from the previous refresh. " + ex.Message;
                if (apps) { _apps = _apps with { Issues = [issue] }; _appsRead = true; }
                else if (services) { _services = _services with { Issues = [issue] }; _servicesRead = true; }
                else { _startup = _startup with { Issues = [issue] }; _startupRead = true; }
                ShowResult(new(false, issue));
            }
        }
        finally
        {
            _refreshing = false;
            if (!_closed) { UpdateLocations(); ApplyQueries(); SetBusy(); EnsureLoaded(); }
        }
    }

    private void ApplyQueries()
    {
        if (!_ready || _closed) return;
        var appRows = InstalledApps.Query(_apps.Items, AppFilter.Text, (AppSort)Math.Max(0, AppSortBox.SelectedIndex));
        AppsList.ItemsSource = appRows.Select((app, i) => new InstalledAppRow(app, i)).ToArray();
        AppCount.Text = $"{appRows.Count} of {_apps.Items.Count} apps";
        LibraryCount.Text = _appsRead ? $"{_apps.Items.Count} registered applications" : "Reading installed applications…";
        AppsEmpty.Text = !_appsRead ? "Reading installed applications…" : _apps.Items.Count == 0
            ? _apps.Issues.Count > 0 ? "Installed applications: Not available. See read details below." : "No registered applications found."
            : "No applications match this filter.";
        AppsEmpty.Visibility = appRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var inventory = ShowingServices ? _services : _startup;
        string filter = StartupFilter.Text.Trim();
        string? location = LocationFilter.SelectedIndex > 0 ? LocationFilter.SelectedItem as string : null;
        var entries = inventory.Items.Where(i => (i.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                i.Command.Contains(filter, StringComparison.OrdinalIgnoreCase) || i.Location.Contains(filter, StringComparison.OrdinalIgnoreCase)) &&
                (location is null || (ShowingServices ? i.StartMode : i.Location) == location))
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        StartupList.ItemsSource = entries.Select((item, i) => new StartupItemRow(item, i, _administrator.Status == AdministratorStatus.Elevated)).ToArray();
        ItemCount.Text = $"{entries.Length} of {inventory.Items.Count} items";
        bool read = ShowingServices ? _servicesRead : _startupRead;
        EnabledCount.Text = read ? inventory.Items.Count(i => i.Enabled == true).ToString() : "—";
        DisabledCount.Text = read ? inventory.Items.Count(i => i.Enabled == false).ToString() : "—";
        UnknownCount.Text = read ? inventory.Items.Count(i => i.Enabled is null).ToString() : "—";
        StartupEmpty.Text = !read ? "Reading local entries…" : inventory.Items.Count == 0
            ? inventory.Issues.Count > 0 ? "Information is incomplete. See read details below." : "No entries found in these sources."
            : "No entries match this filter.";
        StartupEmpty.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var issues = ShowingApps ? _apps.Issues : inventory.Issues;
        ReadIssues.Visibility = issues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReadIssues.Header = $"{issues.Count} local read issue(s) — results may be incomplete";
        IssueText.Text = string.Join("\n\n", issues);
    }

    private void UpdateLocations()
    {
        _changingLocations = true;
        string? previous = LocationFilter.SelectedItem as string;
        LocationFilter.Items.Clear(); LocationFilter.Items.Add(ShowingServices ? "All start modes" : "All locations");
        foreach (var value in (ShowingServices ? _services : _startup).Items.Select(i => ShowingServices ? i.StartMode : i.Location)
                     .OfType<string>().Distinct().Order(StringComparer.OrdinalIgnoreCase)) LocationFilter.Items.Add(value);
        LocationFilter.SelectedIndex = previous is null ? 0 : Math.Max(0, LocationFilter.Items.IndexOf(previous));
        _changingLocations = false;
    }

    private void SetBusy()
    {
        BasicRefreshButton.IsEnabled = RefreshButton.IsEnabled = !_refreshing && !_acting;
        AppsList.IsEnabled = StartupList.IsEnabled = !_refreshing && !_acting;
        LoadingRing.IsActive = _refreshing;
        LoadingRing.Visibility = _refreshing ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Tab_Changed(object sender, RoutedEventArgs e) => ApplyMode();
    private void AppFilter_Changed(object sender, TextChangedEventArgs e) => ApplyQueries();
    private void AppSort_Changed(object sender, SelectionChangedEventArgs e) => ApplyQueries();
    private void StartupFilter_Changed(object sender, TextChangedEventArgs e) => ApplyQueries();
    private void Location_Changed(object sender, SelectionChangedEventArgs e) { if (!_changingLocations) ApplyQueries(); }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    private void Leftovers_Click(object sender, RoutedEventArgs e) => _openLeftovers();

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (_acting || _refreshing || !_active || ((Button)sender).Tag is not InstalledApp app) return;
        _acting = true; SetBusy();
        try
        {
            var result = await _actions.UninstallAsync(app, async target => await ConfirmAsync("Open the official uninstaller?",
                $"{target.Name}\n\nSource: {target.Address}\n\nOfficial command:\n{target.OfficialCommand}\n\n" +
                (target.Quiet ? "Only a quiet uninstall command is registered. After this confirmation it may remove the app without any further prompt.\n\n" : "") +
                "The application's uninstaller controls removal and may request administrator rights. ForestRoute will not delete app files.", "Open uninstaller") && _active && !_closed && ShowingApps);
            if (!_closed) ShowResult(result);
        }
        finally { _acting = false; if (!_closed) { SetBusy(); EnsureLoaded(); } }
    }

    private async void Change_Click(object sender, RoutedEventArgs e)
    {
        if (_acting || _refreshing || !_active || !Header.IsAdvanced || ((Button)sender).Tag is not StartupItem item) return;
        _acting = true; SetBusy();
        try
        {
            bool enabled = item.Enabled != true;
            var result = await _actions.SetEnabledAsync(item, enabled, Header.IsAdvanced, _administrator.Status == AdministratorStatus.Elevated,
                async (target, next) => await ConfirmAsync($"{(next ? "Enable" : "Disable")} {target.Name}?",
                    $"{target.Location}\n{target.PathText}\n\n{target.ChangeDescription(next)}", next ? "Enable" : "Disable") && _active && !_closed && Header.IsAdvanced);
            if (!_closed) ShowResult(result);
        }
        finally { _acting = false; if (!_closed) { SetBusy(); await RefreshAsync(); } }
    }

    private async void Admin_Click(object sender, RoutedEventArgs e)
    {
        if (_acting || !_administrator.CanRestart) return;
        _acting = true; SetBusy();
        try
        {
            if (!await ConfirmAsync("Restart as administrator?", "Windows will request permission. The current session will close only if the elevated instance starts. Unsaved scan results will not transfer. No startup change will be applied automatically; review and confirm it again after restart.", "Restart")) return;
            var result = await _administrator.RestartAsync(() => Application.Current.Exit());
            if (result != AdministratorRestartResult.Started) ShowResult(new(false, $"Administrator restart: {result}. The current session remains open."));
        }
        finally { _acting = false; if (!_closed) SetBusy(); }
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not InstalledApp app || !InstalledAppRow.IsLocalPath(app.InstallPath)) return;
        try
        {
            if (!Directory.Exists(app.InstallPath)) { ShowResult(new(false, "The registered install folder is not available.")); return; }
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
            start.ArgumentList.Add(app.InstallPath);
            using var process = Process.Start(start);
        }
        catch (Exception ex) { ShowResult(new(false, "Could not open the registered install folder. " + ex.Message)); }
    }

    private async Task<bool> ConfirmAsync(string title, string message, string action)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ElementTheme.Dark, Title = title,
            Content = new ScrollViewer { MaxHeight = 350, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } },
            PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        dialog.PrimaryButtonStyle = (Style)Application.Current.Resources["ForestButton"];
        dialog.CloseButtonStyle = (Style)Application.Current.Resources["ForestScanButton"];
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private void ShowResult(StartupActionResult result)
    {
        Notice.Title = result.Succeeded ? "Action requested" : "Action not completed";
        Notice.Message = result.Message;
        Notice.Severity = result.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
        AdminButton.Visibility = result.NeedsAdministrator && _administrator.CanRestart ? Visibility.Visible : Visibility.Collapsed;
        Notice.IsOpen = true;
    }

    public ValueTask DisposeAsync()
    {
        _closed = true; _active = false; _lifetime.Cancel();
        return ValueTask.CompletedTask; // A slow local provider must not block window shutdown.
    }
}

public sealed class InstalledAppRow(InstalledApp app, int index)
{
    public InstalledApp App { get; } = app;
    public Brush Background => StartupItemRow.RowBrush(index);
    public string Initials => App.Name[..Math.Min(2, App.Name.Length)].ToUpperInvariant();
    public string Details => $"{App.Name}\n{App.Publisher} {App.Version}\n{App.Address}\nLast used: {App.LastUsedText}";
    public string RevealLabel => "Open folder for " + App.Name;
    public string UninstallLabel => "Uninstall " + App.Name;
    public bool CanReveal => IsLocalPath(App.InstallPath);
    public static bool IsLocalPath(string path) => Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal);
}

public sealed class StartupItemRow(StartupItem item, int index, bool elevated)
{
    private static readonly Brush Even = new SolidColorBrush(ColorHelper.FromArgb(255, 16, 40, 44));
    private static readonly Brush Odd = new SolidColorBrush(ColorHelper.FromArgb(255, 21, 48, 52));
    public StartupItem Item { get; } = item;
    public Brush Background => RowBrush(index);
    internal static Brush RowBrush(int index) => index % 2 == 0 ? Even : Odd;
    public Brush StatusBrush => (Brush)Application.Current.Resources[Item.Enabled is null ? "ForestAmber" : Item.Enabled.Value ? "ForestAccent" : "ForestMuted"];
    public bool CanChange => Item.Enabled is not null;
    public string ActionLabel => CanChange && Item.RequiresAdmin && !elevated ? "Admin…" : Item.ActionText;
    public string ActionHelp => ActionLabel + " " + Item.Name;
    public string SourceDetail => Item.Registry?.ToString() ?? Item.Location;
}
