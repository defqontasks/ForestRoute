using ForestRoute.Core.Network;
using ForestRoute.Core.Permissions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Views;

public sealed partial class InternetBoosterPage : Page, IAsyncDisposable
{
    private readonly INetworkBackend _backend;
    private readonly NetworkActions _actions;
    private readonly AdministratorAccess _administrator = new();
    private NetworkSnapshot _snapshot = NetworkSnapshot.Empty;
    private CancellationTokenSource? _testCancellation;
    private bool _active, _closed, _busy, _rendering, _ready;
    private bool Elevated => _administrator.Status == AdministratorStatus.Elevated;
    private NetworkAdapterInfo? Selected => AdapterPicker.SelectedItem as NetworkAdapterInfo;

    public InternetBoosterPage() : this(new WindowsNetworkBackend(), new NetworkUndoStore()) { }
    internal InternetBoosterPage(INetworkBackend backend, INetworkUndoStore undo)
    {
        _backend = backend; _actions = new(backend, undo);
        InitializeComponent(); _ready = true;
        Header.ModeChanged += (_, _) => ApplyMode();
        SizeChanged += (_, _) => ApplyLayout();
        ApplyMode(); Render(NetworkSnapshot.Empty);
    }
    public void SetActive(bool active)
    {
        if (_closed || _active == active) return;
        _active = active;
        if (active) _ = RefreshAsync();
        else { _testCancellation?.Cancel(); TestEnabled.IsOn = false; }
    }
    private void ApplyMode()
    {
        NetworkHero.Visibility = BasicPanel.Visibility = Header.IsAdvanced ? Visibility.Collapsed : Visibility.Visible;
        AdvancedPanel.Visibility = RevertButton.Visibility = Header.IsAdvanced ? Visibility.Visible : Visibility.Collapsed;
        if (!Header.IsAdvanced) { _testCancellation?.Cancel(); TestEnabled.IsOn = false; }
        ApplyLayout();
    }
    private void ApplyLayout()
    {
        bool narrow = ActualWidth < 900;
        AdvancedPanel.ColumnDefinitions.Clear(); AdvancedPanel.RowDefinitions.Clear();
        AdvancedPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        if (!narrow) AdvancedPanel.ColumnDefinitions.Add(new ColumnDefinition());
        AdvancedPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (narrow) AdvancedPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(RightColumn, narrow ? 0 : 1); Grid.SetRow(RightColumn, narrow ? 1 : 0);
    }
    private async Task RefreshAsync()
    {
        if (_busy || _closed || !_active) return;
        _busy = true; SetBusy();
        try { var snapshot = await _backend.CaptureAsync(); if (!_closed) Render(snapshot); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (!_closed) { Render(NetworkSnapshot.Empty); Show(new(false, "Local network settings: Not available. " + ex.Message)); } }
        finally { _busy = false; if (!_closed) SetBusy(); }
    }
    internal void Render(NetworkSnapshot snapshot)
    {
        string? selected = Selected?.Id;
        _snapshot = snapshot; _rendering = true;
        AdapterPicker.ItemsSource = snapshot.Adapters;
        AdapterPicker.SelectedItem = snapshot.Adapters.FirstOrDefault(a => a.Id == selected) ?? snapshot.Adapters.FirstOrDefault();
        _rendering = false;
        RenderAdapter();
        var proxy = snapshot.Proxy;
        ProxyEditorPanel.Visibility = proxy is null ? Visibility.Collapsed : Visibility.Visible;
        var http = proxy is null ? new ProxyEndpoint(false, "", "") : ProxyEditor.Get(proxy, "http");
        var https = proxy is null ? new ProxyEndpoint(false, "", "") : ProxyEditor.Get(proxy, "https");
        HttpEnabled.IsOn = http.Enabled; HttpServer.Text = http.Server; HttpPort.Text = http.Port;
        HttpsEnabled.IsOn = https.Enabled; HttpsServer.Text = https.Server; HttpsPort.Text = https.Port;
        AutomaticProxy.Text = proxy?.AutomaticText ?? "Not available";
        BypassList.Text = proxy is null ? "Not available" : string.IsNullOrEmpty(proxy.Bypass) ? "None configured" : proxy.Bypass;
        ProxyNote.Text = proxy is null ? "Not available" : !snapshot.ProxyEditable
            ? "Editing: Not available — policy or a proxy format that cannot be safely edited here. Current proxy string: " + proxy.Server
            : "Automatic proxy, bypass list and other configured protocols are preserved.";
        ThrottlingState.Text = snapshot.Throttling?.Display ?? "Not available";
        ThrottlingInput.Text = snapshot.Throttling?.Value?.ToString() ?? "";
        ThrottlingInput.PlaceholderText = snapshot.Throttling is null ? "Not available" : "Not configured";
        ReadIssues.Text = string.Join("\n", snapshot.Issues);
        SetBusy();
    }
    private void RenderAdapter()
    {
        var adapter = Selected;
        AdapterDetails.Text = adapter is null ? "No network adapters available." : adapter.Description + " · " + adapter.Status;
        BasicDns.Text = adapter?.DnsText ?? "Not available";
        DnsInput.Text = adapter?.Dns?.EditText ?? "";
        DnsInput.PlaceholderText = adapter?.Dns is null ? "Not available" : "Use the network's DNS";
        DnsMode.Text = (adapter?.Dns?.Description ?? "Not available") + "\nCurrent servers: " + (adapter?.DnsText.Replace("\n", ", ") ?? "Not available");
        PowerState.Text = adapter?.Power is null ? "Not available — the driver does not expose a readable power-management setting." : "Current: " + (adapter.Power.Enabled ? "Enabled" : "Disabled");
        PowerEnabled.IsOn = adapter?.Power?.Enabled ?? false;
        PowerEnabled.Visibility = adapter?.Power is null ? Visibility.Collapsed : Visibility.Visible;
        if (!string.IsNullOrWhiteSpace(adapter?.Issue)) AdapterDetails.Text += "\n" + adapter.Issue;
        SetBusy();
    }
    private void SetBusy()
    {
        if (!_ready) return;
        RefreshButton.IsEnabled = AdapterPicker.IsEnabled = !_busy;
        LoadingRing.IsActive = _busy; LoadingRing.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        BasicFlushButton.IsEnabled = AdvancedFlushButton.IsEnabled = !_busy;
        DnsInput.IsEnabled = SetDnsButton.IsEnabled = !_busy && Selected?.Dns is not null;
        foreach (var input in ProxyEditorPanel.Children.OfType<Control>()) input.IsEnabled = !_busy && _snapshot.ProxyEditable;
        SetProxyButton.IsEnabled = !_busy && _snapshot.ProxyEditable;
        PowerEnabled.IsEnabled = SetPowerButton.IsEnabled = !_busy && Selected?.Power is not null;
        ThrottlingInput.IsEnabled = SetThrottlingButton.IsEnabled = !_busy && _snapshot.Throttling is not null;
        TestEnabled.IsEnabled = !_busy;
        TestHost.IsEnabled = TestButton.IsEnabled = !_busy && TestEnabled.IsOn;
        AdminPanel.Visibility = Elevated ? Visibility.Collapsed : Visibility.Visible;
        AdminButton.IsEnabled = !_busy && _administrator.CanRestart;
        try
        {
            var previous = _actions.Previous;
            RevertButton.IsEnabled = !_busy && previous is not null;
            UndoNote.Text = previous is null ? "No previous change saved. Revert restores the exact previous setting after a saved DNS, proxy, adapter power or throttling change."
                : $"Saved undo: {NetworkActions.SettingName(previous.Setting)}\n{previous.AdapterName}\n{previous.Before.Describe(previous.Setting)}";
        }
        catch (Exception ex) { RevertButton.IsEnabled = false; UndoNote.Text = "Saved undo: Not available. " + ex.Message; }
    }
    private async Task Act(Func<Task<NetworkActionResult>> action)
    {
        if (_busy || !_active || _closed) return;
        _busy = true; SetBusy();
        try { Show(await action()); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Show(new(false, ex.Message)); }
        finally { _busy = false; if (!_closed) { SetBusy(); await RefreshAsync(); } }
    }
    private Task<bool> ConfirmChange(NetworkConfirmation confirmation) => Confirm(confirmation, requireAdvanced: true);
    private async Task<bool> Confirm(NetworkConfirmation confirmation, bool requireAdvanced)
    {
        if (!_active || _closed || (requireAdvanced && !Header.IsAdvanced)) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = confirmation.Title,
            Content = new ScrollViewer { MaxHeight = 440, Content = new TextBlock { Text = confirmation.Message, TextWrapping = TextWrapping.Wrap } },
            PrimaryButtonText = confirmation.Action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && _active && !_closed && (!requireAdvanced || Header.IsAdvanced);
    }
    private void Show(NetworkActionResult result)
    {
        if (_closed) return;
        ResultBar.Message = result.Message; ResultBar.Title = result.Succeeded ? "Completed" : "Network settings";
        ResultBar.Severity = result.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Informational; ResultBar.IsOpen = true;
    }
    private void Adapter_Changed(object sender, SelectionChangedEventArgs e) { if (_ready && !_rendering) RenderAdapter(); }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    private async void Flush_Click(object sender, RoutedEventArgs e) => await Act(() => _actions.FlushAsync(Elevated, c => Confirm(c, false)));
    private async void Revert_Click(object sender, RoutedEventArgs e) => await Act(() => _actions.RevertAsync(Elevated, ConfirmChange));
    private async void Dns_Click(object sender, RoutedEventArgs e) => await Act(() =>
    {
        var adapter = Selected ?? throw new InvalidOperationException("No adapter selected.");
        return _actions.ApplyAsync(NetworkSetting.Dns, adapter.Id, adapter.Name, new(Dns: adapter.Dns), new(Dns: DnsConfiguration.Parse(DnsInput.Text)), Elevated, ConfirmChange);
    });
    private async void Proxy_Click(object sender, RoutedEventArgs e) => await Act(() =>
    {
        var proxy = _snapshot.Proxy ?? throw new InvalidOperationException("Proxy settings are not available.");
        var desired = ProxyEditor.Apply(proxy, new(HttpEnabled.IsOn, HttpServer.Text, HttpPort.Text), new(HttpsEnabled.IsOn, HttpsServer.Text, HttpsPort.Text));
        return _actions.ApplyAsync(NetworkSetting.Proxy, "", "Current Windows user · LAN", new(Proxy: proxy), new(Proxy: desired), Elevated, ConfirmChange);
    });
    private async void Power_Click(object sender, RoutedEventArgs e) => await Act(() =>
    {
        var adapter = Selected ?? throw new InvalidOperationException("No adapter selected.");
        var power = adapter.Power ?? throw new InvalidOperationException("Adapter power setting is not available.");
        return _actions.ApplyAsync(NetworkSetting.AdapterPower, adapter.Id, adapter.Name, new(Power: power), new(Power: power with { Enabled = PowerEnabled.IsOn }), Elevated, ConfirmChange);
    });
    private async void Throttling_Click(object sender, RoutedEventArgs e) => await Act(() =>
        _actions.ApplyAsync(NetworkSetting.NetworkThrottlingIndex, "", "This PC", new(Throttling: _snapshot.Throttling),
            new(Throttling: new(NetworkInput.ParseThrottling(ThrottlingInput.Text))), Elevated, ConfirmChange));
    private void Test_Toggled(object sender, RoutedEventArgs e) { if (_ready) SetBusy(); }
    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_active || !Header.IsAdvanced || !TestEnabled.IsOn) return;
        _busy = true; SetBusy(); _testCancellation = new CancellationTokenSource();
        TestResults.Text = "Testing the entered host…";
        try { TestResults.Text = await _actions.TestLatencyAsync(TestHost.Text, true, true, _testCancellation.Token); }
        catch (OperationCanceledException) { TestResults.Text = "Test cancelled or timed out. No further pings were sent."; }
        catch (Exception ex) { TestResults.Text = "Test could not finish. " + ex.Message; }
        finally { _testCancellation.Dispose(); _testCancellation = null; _busy = false; if (!_closed) SetBusy(); }
    }
    private async void Admin_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_administrator.CanRestart) return;
        await Act(async () =>
        {
            if (!await Confirm(new("Restart as administrator?", "Windows will request permission. The current session closes only if the elevated instance starts. Unsaved scan results will not transfer. No network change is applied automatically; review and confirm it again after restarting.", "Restart"), false))
                return new(false, "Cancelled. Nothing was changed.");
            var result = await _administrator.RestartAsync(() => Application.Current.Exit());
            return new(false, "Administrator restart: " + result);
        });
    }
    public ValueTask DisposeAsync()
    {
        _closed = true; _active = false; _testCancellation?.Cancel();
        return ValueTask.CompletedTask;
    }
}
