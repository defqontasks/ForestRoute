using System.Collections.ObjectModel;
using System.ComponentModel;
using ForestRoute.Controls;
using ForestRoute.Core.Health;
using ForestRoute.Core.Permissions;
using ForestRoute.Core.Temperatures;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ForestRoute.Views;

public sealed partial class SystemHealthPage : Page, IAsyncDisposable
{
    private readonly WindowsMetricsSampler _metrics = new();
    private readonly WindowsProcesses _processes = new();
    private readonly ProcessActions _actions = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly TemperatureService _temperatures = ((App)Application.Current).Temperatures;
    private readonly AdministratorAccess _administrator = new();
    private readonly DispatcherTimer _temperatureTimer = new() { Interval = TemperatureService.SampleInterval };
    private bool _temperatureRefreshing, _restarting;
    private readonly ObservableCollection<HealthProcessRow> _rows = [];
    private readonly HealthTile _cpu, _memory, _disk, _network;
    private IReadOnlyList<ProcessSnapshot> _snapshot = [];
    private IReadOnlyList<DriveSnapshot> _drives = [];
    private Task _refreshTask = Task.CompletedTask, _storageTask = Task.CompletedTask;
    private DateTimeOffset _nextStorage;
    private bool _active, _closed, _refreshing, _acting, _ready, _reset = true, _changingUsers;
    private ProcessSort _sort = ProcessSort.Cpu;
    private bool _descending = true;
    private int _generation;

    public SystemHealthPage()
    {
        InitializeComponent();
        _cpu = new("CPU", "\uE950", ColorHelper.FromArgb(255, 124, 252, 76), "Processor utilisation", true, 100);
        _memory = new("Memory", "\uE964", ColorHelper.FromArgb(255, 123, 214, 205), "Memory in use", true, 100);
        _disk = new("Disk I/O", "\uEDA2", ColorHelper.FromArgb(255, 238, 188, 95), "Read / write activity", false);
        _network = new("Network", "\uE701", ColorHelper.FromArgb(255, 109, 212, 228), "Down / up throughput", false);
        int column = 0;
        foreach (var tile in new[] { _cpu, _memory, _disk, _network }) { Grid.SetColumn(tile, column++); Tiles.Children.Add(tile); }
        UserFilter.Items.Add("All users"); UserFilter.SelectedIndex = 0;
        ProcessesList.ItemsSource = _rows;
        StorageList.ItemsSource = new[] { StorageHealthSnapshot.Unavailable };
        _timer.Tick += (_, _) => Refresh();
        _temperatureTimer.Tick += (_, _) => RefreshTemperatures();
        Temperatures.RestartRequested += RestartForTemperatures;
        Temperatures.SetRestartEnabled(_administrator.CanRestart);
        Header.ModeChanged += (_, _) => ApplyMode();
        _ready = true;
        ApplyMode();
    }

    public void SetActive(bool active)
    {
        if (_closed || _active == active) return;
        _active = active; _generation++; _reset = true;
        _temperatures.SetActive(active);
        if (active)
        {
            foreach (var tile in new[] { _cpu, _memory, _disk, _network }) tile.ClearHistory();
            _timer.Start(); Refresh();
            _temperatureTimer.Start(); RefreshTemperatures();
        }
        else { _timer.Stop(); _temperatureTimer.Stop(); }
    }

    private void ApplyMode()
    {
        if (!_ready) return;
        _generation++;
        bool advanced = Header.IsAdvanced;
        Temperatures.SetAdvanced(advanced);
        ProcessesPanel.Visibility = StoragePanel.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
        LiveRow.Visibility = advanced ? Visibility.Collapsed : Visibility.Visible;
        foreach (var tile in new[] { _cpu, _memory, _disk, _network }) tile.SetAdvanced(advanced);
        Footnote.Text = advanced
            ? "Drive health is reported by Windows; it is not a full SMART diagnosis. Drive health refreshes every 30 seconds; the Temperatures card samples approximately every 2 seconds while visible. Missing sensors are labelled Not available. Close app and End task require confirmation; unsaved work may be lost. Users without a locally known name are shown by SID."
            : "Drive usage reflects local volume information. Activity updates approximately every second; unavailable counters are labelled Not available. All measurements stay on this PC.";
        UpdateButtons(); Refresh();
    }

    private void Refresh()
    {
        if (!_active || _closed || _refreshing) return;
        _refreshTask = RefreshAsync();
        if (Header.IsAdvanced && _storageTask.IsCompleted && DateTimeOffset.UtcNow >= _nextStorage)
            _storageTask = RefreshStorageAsync();
    }

    private async void RefreshTemperatures()
    {
        if (_closed || !_active || _temperatureRefreshing) return;
        _temperatureRefreshing = true;
        try
        {
            var snapshot = await _temperatures.SampleAsync();
            if (!_closed && _active && snapshot is not null) Temperatures.Render(snapshot);
        }
        finally { _temperatureRefreshing = false; }
    }

    private async void RestartForTemperatures(object? sender, EventArgs e)
    {
        if (_restarting || !_administrator.CanRestart || _closed) return;
        _restarting = true; Temperatures.SetRestartEnabled(false);
        try
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Restart as administrator?",
                Content = "Windows will request permission. This session closes only if the elevated instance starts. Unsaved scan results and sensor history will not transfer. Administrator access does not guarantee that this hardware exposes sensors.",
                PrimaryButtonText = "Restart as administrator", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || !_active) return;
            var result = await _administrator.RestartAsync(() => ((App)Application.Current).CloseForRestart());
            if (result != AdministratorRestartResult.Started)
            {
                Notice.Title = "Administrator restart"; Notice.Message = $"{result}. The current session remains open.";
                Notice.Severity = InfoBarSeverity.Informational; Notice.IsOpen = true;
            }
        }
        finally { _restarting = false; if (!_closed) Temperatures.SetRestartEnabled(_administrator.CanRestart); }
    }

    private async Task RefreshAsync()
    {
        _refreshing = true;
        int generation = _generation;
        bool advanced = Header.IsAdvanced, reset = _reset;
        _reset = false;
        try
        {
            var data = await Task.Run(() =>
            {
                if (reset) { _metrics.Reset(); _processes.Reset(); }
                var metrics = _metrics.Capture();
                var processes = advanced ? _processes.Capture() : null;
                return (Metrics: metrics, Processes: processes);
            });
            if (_closed || !_active || generation != _generation) return;
            var m = data.Metrics;
            _cpu.Update(HealthText.Percent(m.CpuPercent), "", m.CpuPercent);
            _memory.Update(m.Memory is { } ram ? HealthText.Bytes((double)ram.UsedBytes) : HealthText.Unavailable,
                m.Memory is { } total ? $"/ {HealthText.Bytes((double)total.TotalBytes)}" : "",
                m.Memory is { } mem ? mem.UsedBytes * 100d / mem.TotalBytes : null);
            _disk.Update("Read " + HealthText.Rate(m.Disk.IncomingBytesPerSecond), "Write " + HealthText.Rate(m.Disk.OutgoingBytesPerSecond), m.Disk.IncomingBytesPerSecond, m.Disk.OutgoingBytesPerSecond);
            _network.Update("Down " + HealthText.Rate(m.Network.IncomingBytesPerSecond), "Up " + HealthText.Rate(m.Network.OutgoingBytesPerSecond), m.Network.IncomingBytesPerSecond, m.Network.OutgoingBytesPerSecond);
            if (!_drives.SequenceEqual(m.Drives)) { _drives = m.Drives; DrivesList.ItemsSource = _drives; }
            DriveCount.Text = $"{_drives.Count} volume{(_drives.Count == 1 ? "" : "s")}";
            DrivesEmpty.Visibility = _drives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (data.Processes is { } processes)
            {
                _snapshot = processes;
                UpdateUsers(); ApplyProcessQuery();
            }
            LiveStatus.Text = "Refreshes approximately every second";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closed && _active)
            {
                foreach (var tile in new[] { _cpu, _memory, _disk, _network }) tile.Update(HealthText.Unavailable, "", null);
                _snapshot = []; ApplyProcessQuery();
                LiveStatus.Text = "Metrics unavailable · retrying";
                Notice.Title = "Some system information is not available"; Notice.Message = ex.Message;
                Notice.Severity = InfoBarSeverity.Warning; Notice.IsOpen = true;
            }
        }
        finally { _refreshing = false; }
    }

    private async Task RefreshStorageAsync()
    {
        _nextStorage = DateTimeOffset.UtcNow.AddSeconds(30);
        var rows = await Task.Run(WindowsStorageHealth.Capture);
        if (!_closed) StorageList.ItemsSource = rows;
    }

    private void UpdateUsers()
    {
        string selected = UserFilter.SelectedItem as string ?? "All users";
        string[] users = ["All users", .. _snapshot.Select(p => p.UserText).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        if (UserFilter.Items.Cast<string>().SequenceEqual(users)) return;
        _changingUsers = true;
        UserFilter.Items.Clear(); foreach (string user in users) UserFilter.Items.Add(user);
        UserFilter.SelectedItem = users.Contains(selected) ? selected : "All users";
        _changingUsers = false;
    }

    private void ApplyProcessQuery()
    {
        if (!_ready) return;
        string? user = UserFilter.SelectedIndex > 0 ? UserFilter.SelectedItem as string : null;
        var filtered = ProcessQuery.Apply(_snapshot, ProcessFilter.Text, user, _sort, _descending);
        var selected = (ProcessesList.SelectedItem as HealthProcessRow)?.Snapshot;
        var existing = _rows.ToDictionary(r => (r.Id, r.Snapshot.StartedUtcTicks));
        var wanted = filtered.Select(p => (p.Id, p.StartedUtcTicks)).ToHashSet();
        for (int i = _rows.Count - 1; i >= 0; i--) if (!wanted.Contains((_rows[i].Id, _rows[i].Snapshot.StartedUtcTicks))) _rows.RemoveAt(i);
        for (int i = 0; i < filtered.Count; i++)
        {
            var p = filtered[i];
            if (!existing.TryGetValue((p.Id, p.StartedUtcTicks), out var row)) { row = new(p); _rows.Insert(i, row); }
            else { int old = _rows.IndexOf(row); if (old != i) _rows.Move(old, i); }
            row.Update(p, i);
        }
        if (selected is not null) ProcessesList.SelectedItem = _rows.FirstOrDefault(r => r.Id == selected.Id && r.Snapshot.StartedUtcTicks == selected.StartedUtcTicks);
        ProcessesEmpty.Text = _snapshot.Count == 0 ? "Process information: Not available" : "No processes match this filter.";
        ProcessesEmpty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProcessCount.Text = $"{_rows.Count} of {_snapshot.Count} processes · updates approximately every second";
        UpdateButtons();
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var sort = Enum.Parse<ProcessSort>((string)((Button)sender).Tag);
        _descending = _sort == sort ? !_descending : sort is ProcessSort.Cpu or ProcessSort.Memory;
        _sort = sort;
        foreach (var button in new[] { NameSort, PidSort, CpuSort, MemorySort, UserSort })
        {
            string label = (string)button.Tag;
            button.Content = (label == "Pid" ? "PID" : label == "Cpu" ? "CPU" : label) + (label == _sort.ToString() ? (_descending ? " ↓" : " ↑") : "");
        }
        ApplyProcessQuery();
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => ApplyProcessQuery();
    private void User_Changed(object sender, SelectionChangedEventArgs e) { if (!_changingUsers) ApplyProcessQuery(); }
    private void Process_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void UpdateButtons()
    {
        if (!_ready) return;
        CloseButton.IsEnabled = EndButton.IsEnabled = Header.IsAdvanced && !_acting && ProcessesList.SelectedItem is HealthProcessRow { Snapshot.CanEnd: true };
    }
    private async void Close_Click(object sender, RoutedEventArgs e) => await ActAsync(ProcessAction.CloseWindow);
    private async void End_Click(object sender, RoutedEventArgs e) => await ActAsync(ProcessAction.EndTask);

    private async Task ActAsync(ProcessAction action)
    {
        if (_acting || !_active || !Header.IsAdvanced || ProcessesList.SelectedItem is not HealthProcessRow row) return;
        _acting = true; UpdateButtons();
        try
        {
            var result = await _actions.ExecuteAsync(row.Snapshot, action, Header.IsAdvanced, async (target, kind) =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot, RequestedTheme = ElementTheme.Dark,
                    Title = kind == ProcessAction.EndTask ? "End this task?" : "Ask this app to close?",
                    Content = $"{target.Name} (PID {target.Id})\n\n" + (kind == ProcessAction.EndTask
                        ? "Windows will end this process. Unsaved work may be lost."
                        : "ForestRoute will ask the application's main window to close. Unsaved work may be lost; the application may ask you to save."),
                    PrimaryButtonText = kind == ProcessAction.EndTask ? "End task" : "Close app",
                    CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
                };
                return await dialog.ShowAsync() == ContentDialogResult.Primary && _active && Header.IsAdvanced && !_closed;
            });
            if (_closed) return;
            Notice.Title = result.Succeeded ? "Process action" : "No process action completed";
            Notice.Message = result.Message;
            Notice.Severity = result.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
            Notice.IsOpen = true;
        }
        finally { _acting = false; UpdateButtons(); }
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true; _active = false; _timer.Stop();
        _temperatureTimer.Stop(); _temperatures.SetActive(false);
        await _refreshTask;
        _metrics.Dispose();
        // WMI owns only its worker-local handles; closing the window never waits on a storage provider.
    }
}

public sealed class HealthProcessRow(ProcessSnapshot snapshot) : INotifyPropertyChanged
{
    private static readonly Brush EvenRow = new SolidColorBrush(ColorHelper.FromArgb(255, 16, 40, 44));
    private static readonly Brush OddRow = new SolidColorBrush(ColorHelper.FromArgb(255, 21, 48, 52));
    public ProcessSnapshot Snapshot { get; private set; } = snapshot;
    public int Id => Snapshot.Id;
    public string Name => Snapshot.Name;
    public string Initials => Name[..Math.Min(2, Name.Length)].ToUpperInvariant();
    public Brush RowBackground { get; private set; } = EvenRow;
    public string CpuText => Snapshot.CpuText;
    public string MemoryText => Snapshot.MemoryText;
    public string UserText => Snapshot.UserText;
    public event PropertyChangedEventHandler? PropertyChanged;
    public override string ToString() => $"{Name} (PID {Id})";
    public void Update(ProcessSnapshot snapshot, int index)
    {
        Snapshot = snapshot;
        RowBackground = index % 2 == 0 ? EvenRow : OddRow;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}
