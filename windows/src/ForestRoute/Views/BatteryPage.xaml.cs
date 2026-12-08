using ForestRoute.Core.Battery;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ForestRoute.Views;

public sealed partial class BatteryPage : Page, IAsyncDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(20) };
    private bool _active, _closed, _refreshing;
    private int _generation;

    public BatteryPage()
    {
        InitializeComponent();
        Header.ModeChanged += (_, _) => ApplyMode();
        _timer.Tick += (_, _) => Refresh();
        SizeChanged += (_, _) => ApplyLayout();
        Render(BatterySnapshot.Empty);
        ApplyMode();
    }

    public void SetActive(bool active)
    {
        if (_closed || _active == active) return;
        _active = active; _generation++;
        if (active) { _timer.Start(); Refresh(); }
        else _timer.Stop();
    }

    private async void Refresh()
    {
        if (!_active || _closed || _refreshing) return;
        _refreshing = true;
        int generation = _generation;
        try
        {
            // Device I/O stays off the UI thread. At most one capture runs at once.
            var snapshot = await Task.Run(WindowsBatteryReader.Capture);
            if (_active && !_closed && generation == _generation) Render(snapshot);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_active && !_closed && generation == _generation) Render(BatterySnapshot.Empty);
        }
        finally
        {
            _refreshing = false;
            if (_active && !_closed && generation != _generation) Refresh();
        }
    }

    private void ApplyMode()
    {
        BasicPanel.Visibility = Header.IsAdvanced ? Visibility.Collapsed : Visibility.Visible;
        AdvancedPanel.Visibility = Header.IsAdvanced ? Visibility.Visible : Visibility.Collapsed;
        ApplyLayout();
    }

    private void ApplyLayout()
    {
        if (ActualWidth <= 0) return;
        HeroWave.Width = Math.Min(560, ActualWidth * 0.4);
        LayoutCards(BasicMetrics, ActualWidth < 790, BasicHealthCard, BasicCyclesCard);
        LayoutCards(AdvancedMetrics, ActualWidth < 900, ChargeCard, HealthCard, CyclesCard);
        LayoutCards(AdvancedDetails, ActualWidth < 900, CapacityCard, AdapterCard);
        if (ActualWidth >= 900) AdvancedDetails.ColumnDefinitions[0].Width = new GridLength(1.4, GridUnitType.Star);
    }

    private static void LayoutCards(Grid grid, bool stacked, params FrameworkElement[] cards)
    {
        grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
        for (int i = 0; i < (stacked ? 1 : cards.Length); i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < (stacked ? cards.Length : 1); i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < cards.Length; i++) { Grid.SetColumn(cards[i], stacked ? 0 : i); Grid.SetRow(cards[i], stacked ? i : 0); }
    }

    private void Render(BatterySnapshot snapshot)
    {
        PowerSummary.Text = snapshot.PowerSummary;
        var statusBrush = (Brush)Application.Current.Resources[snapshot.HasBattery == true && snapshot.AdapterAttached == true ? "ForestAccent" : "ForestMuted"];
        PowerSummary.Foreground = PowerDot.Fill = statusBrush;
        BasicStatus.Text = AdvancedStatus.Text = AdapterChargingState.Text = snapshot.StatusText;
        var chargingBrush = (Brush)Application.Current.Resources[snapshot.IsCharging == true ? "ForestAccent" : "ForestMuted"];
        BasicStatus.Foreground = AdvancedStatus.Foreground = AdapterChargingState.Foreground = chargingBrush;
        BasicCharge.Text = AdvancedCharge.Text = AdapterCharge.Text = snapshot.ChargeText;
        BasicCharge.FontSize = snapshot.ChargePercent.HasValue ? 72 : 26;
        AdvancedCharge.FontSize = snapshot.ChargePercent.HasValue ? 38 : 16;
        BasicCycles.Text = AdvancedCycles.Text = snapshot.CyclesText;
        BasicCycles.FontSize = AdvancedCycles.FontSize = snapshot.CycleCount.HasValue ? 44 : 20;
        BasicChargeGauge.Update(snapshot); AdvancedChargeGauge.Update(snapshot);
        BasicHealthGauge.Update(snapshot); AdvancedHealthGauge.Update(snapshot);
        BasicAdapter.Text = AdvancedAdapter.Text = snapshot.AdapterText;
        BasicAdapterDescription.Text = AdvancedAdapterDescription.Text = snapshot.AdapterDescription;
        BasicWatts.Text = AdvancedWatts.Text = snapshot.AdapterWattsText;
        BasicWatts.FontSize = snapshot.AdapterWatts.HasValue ? 28 : 20;
        DesignCapacity.Text = snapshot.DesignCapacityText; FullCapacity.Text = snapshot.FullChargeCapacityText;
        CapacityRetained.Text = snapshot.HealthText; CapacityDifference.Text = snapshot.CapacityDifferenceText;
        CapacityRetained.FontSize = snapshot.HealthPercent.HasValue ? 32 : 20;
        CapacityDifference.FontSize = snapshot.HealthPercent.HasValue ? 25 : 20;
        // Missing data draws no progress, never a fabricated healthy ring or full bar.
        DesignBar.Value = snapshot.DesignCapacity.HasValue ? 100 : 0;
        FullBar.Value = Math.Clamp(snapshot.HealthPercent ?? 0, 0, 100);
        AutomationProperties.SetName(DesignBar, "Design capacity: " + snapshot.DesignCapacityText);
        AutomationProperties.SetName(FullBar, "Full-charge capacity: " + snapshot.FullChargeCapacityText + ". Capacity retained: " + snapshot.HealthText);
        CapacityNote.Text = snapshot.CapacityNote;
    }

    public ValueTask DisposeAsync()
    {
        _closed = true; _active = false; _generation++; _timer.Stop();
        // Capture owns/disposes its native handles. Window close never waits on a device driver.
        return ValueTask.CompletedTask;
    }
}
