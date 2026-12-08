using ForestRoute.Core;
using ForestRoute.Core.Chrome;
using ForestRoute.Modules;
using ForestRoute.Views;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace ForestRoute;

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<string, (Button Navigation, ContentControl Content)> _sections;
    // The only page-selection state. Buttons have no IsChecked/IsSelected state.
    private string _currentSection = "disk-usage";

    public MainWindow(ModuleRegistry modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        InitializeComponent();
        Title = AppIdentity.Name;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = ColorHelper.FromArgb(255, 244, 248, 247);
        AppWindow.TitleBar.ButtonInactiveForegroundColor = ColorHelper.FromArgb(255, 150, 177, 181);
        AppWindow.TitleBar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(255, 32, 65, 67);
        AppWindow.TitleBar.ButtonPressedBackgroundColor = ColorHelper.FromArgb(255, 48, 90, 77);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "brand", "ForestRoute.ico"));
        AppWindow.Resize(new SizeInt32(1560, 980));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 1180;
            presenter.PreferredMinimumHeight = 740;
        }
        _sections = new()
        {
            ["disk-usage"] = (DiskNavigation, DiskContent),
            ["largest-files"] = (LargestFilesNavigation, LargestFilesContent),
            ["file-types"] = (FileTypesNavigation, FileTypesContent),
            ["visual-map"] = (VisualMapNavigation, VisualMapContent),
            ["duplicates"] = (DuplicatesNavigation, DuplicatesContent),
            ["old-files"] = (OldFilesNavigation, OldFilesContent),
            ["leftovers"] = (LeftoversNavigation, LeftoversContent),
            ["quick-cleanups"] = (QuickCleanupsNavigation, QuickCleanupsContent),
            ["compare"] = (CompareNavigation, CompareContent),
            ["system-health"] = (SystemHealthNavigation, SystemHealthContent),
            ["startup-apps"] = (StartupAppsNavigation, StartupAppsContent),
            ["battery"] = (BatteryNavigation, BatteryContent),
            ["internet-booster"] = (InternetBoosterNavigation, InternetBoosterContent),
            ["privacy"] = (PrivacyNavigation, PrivacyContent)
        };
        // Preserve the shared Explorer and all tool instances across navigation.
        var explorer = (ExplorerPage)modules.Modules.First(module => module.Id == "explorer").CreateView();
        DiskContent.Content = explorer;
        LargestFilesContent.Content = new LargestFilesPage(explorer, GoToDiskUsage);
        FileTypesContent.Content = new FileTypesPage(explorer, GoToDiskUsage);
        VisualMapContent.Content = new VisualMapPage(explorer, GoToDiskUsage);
        DuplicatesContent.Content = new DuplicatesPage(explorer, GoToDiskUsage);
        LeftoversContent.Content = modules.Modules.First(module => module.Id == "leftovers").CreateView();
        OldFilesContent.Content = new OldFilesPage(explorer, GoToDiskUsage);
        QuickCleanupsContent.Content = new QuickCleanupsPage();
        CompareContent.Content = new ComparePage(explorer, GoToDiskUsage);
        SystemHealthContent.Content = new SystemHealthPage();
        StartupAppsContent.Content = new StartupAppsPage(() => { SetExpanded(true); SelectSection("leftovers"); });
        BatteryContent.Content = new BatteryPage();
        InternetBoosterContent.Content = new InternetBoosterPage();
        PrivacyContent.Content = new PrivacyPage();

        ApplyExpansion();
        UpdateBatteryVisibility();
        SelectSection("disk-usage");
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated) UpdateBatteryVisibility();
        };
        Closed += async (_, _) =>
        {
            var views = _sections.Values.Select(section => section.Content.Content).OfType<IAsyncDisposable>();
            await Task.WhenAll(views.Select(view => view.DisposeAsync().AsTask()));
        };
    }

    private void Navigate_Click(object sender, RoutedEventArgs e) => SelectSection((string)((Button)sender).Tag);

    private void SelectSection(string key)
    {
        if (!_sections.TryGetValue(key, out var target) || target.Navigation.Visibility != Visibility.Visible) return;
        _currentSection = key;
        foreach (var (sectionKey, section) in _sections)
        {
            bool current = sectionKey == _currentSection;
            section.Content.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            section.Navigation.Background = current ? ResourceBrush("ForestSelection") : new SolidColorBrush(Colors.Transparent);
            section.Navigation.BorderBrush = current ? ResourceBrush("ForestAccent") : new SolidColorBrush(Colors.Transparent);
            var row = (StackPanel)section.Navigation.Content;
            ((FontIcon)row.Children[0]).Foreground = ResourceBrush(current ? "ForestAccent" : "ForestMuted");
            ((TextBlock)row.Children[1]).Foreground = ResourceBrush(current ? "ForestText" : "ForestMuted");
            AutomationProperties.SetItemStatus(section.Navigation, current ? "Current page" : "");
        }
        (VisualMapContent.Content as VisualMapPage)?.SetActive(key == "visual-map");
        (OldFilesContent.Content as OldFilesPage)?.SetActive(key == "old-files");
        (SystemHealthContent.Content as SystemHealthPage)?.SetActive(key == "system-health");
        (StartupAppsContent.Content as StartupAppsPage)?.SetActive(key == "startup-apps");
        (BatteryContent.Content as BatteryPage)?.SetActive(key == "battery");
        (InternetBoosterContent.Content as InternetBoosterPage)?.SetActive(key == "internet-booster");
        (PrivacyContent.Content as PrivacyPage)?.SetActive(key == "privacy");
    }

    private static Brush ResourceBrush(string resource) => (Brush)Application.Current.Resources[resource];

    private void GoToDiskUsage()
    {
        SetExpanded(true);
        SelectSection("disk-usage");
    }

    private void DiskCleaner_Click(object sender, RoutedEventArgs e) => SetExpanded(!ChromePreferences.Current.DiskCleanerExpanded);

    private void DiskCleaner_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
        SetExpanded(e.Key == VirtualKey.Right);
        e.Handled = true;
    }

    private void SetExpanded(bool expanded)
    {
        ChromePreferences.Current.SetDiskCleanerExpanded(expanded);
        ApplyExpansion();
    }

    private void ApplyExpansion()
    {
        bool expanded = ChromePreferences.Current.DiskCleanerExpanded;
        // Keep the bright canopy below the longer, expanded tree at small window heights.
        ForestArtwork.Height = expanded ? 260 : 420;
        ForestFadeMiddle.Offset = expanded ? 0.65 : 0.18;
        ForestFadeEnd.Offset = expanded ? 0.88 : 0.48;
        DiskCleanerChildren.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        DiskCleanerChevron.Glyph = expanded ? "\uE70D" : "\uE76C";
        AutomationProperties.SetName(DiskCleanerHeader, (expanded ? "Collapse" : "Expand") + " Disk Cleaner");
        AutomationProperties.SetItemStatus(DiskCleanerHeader, expanded ? "Expanded" : "Collapsed");
        AutomationProperties.SetHelpText(DiskCleanerHeader, ChromePreferences.Current.LastSaveSucceeded
            ? "Show or hide Disk Cleaner tools. The current page stays open."
            : "Changed for this session. The preference could not be saved.");
    }

    private void UpdateBatteryVisibility()
    {
        bool present = BatteryPresence.Detect();
        BatteryNavigation.Visibility = present ? Visibility.Visible : Visibility.Collapsed;
        if (!present && _currentSection == "battery") SelectSection("disk-usage");
    }
}
