using ForestRoute.Core.Chrome;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Controls;

public sealed partial class SectionHeader : UserControl
{
    private bool _restoring;
    public event EventHandler? ModeChanged;
    public bool IsAdvanced => ChromePreferences.Current.IsAdvanced(SectionKey);

    public static readonly DependencyProperty HeadingProperty = DependencyProperty.Register(
        nameof(Heading), typeof(string), typeof(SectionHeader), new PropertyMetadata(""));
    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(SectionHeader), new PropertyMetadata(""));
    public static readonly DependencyProperty SectionKeyProperty = DependencyProperty.Register(
        nameof(SectionKey), typeof(string), typeof(SectionHeader), new PropertyMetadata("", OnSectionChanged));
    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(
        nameof(Actions), typeof(UIElement), typeof(SectionHeader), new PropertyMetadata(null, OnActionsChanged));

    public string Heading { get => (string)GetValue(HeadingProperty); set => SetValue(HeadingProperty, value); }
    public string Subtitle { get => (string)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public string SectionKey { get => (string)GetValue(SectionKeyProperty); set => SetValue(SectionKeyProperty, value); }
    public UIElement? Actions { get => (UIElement?)GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }

    public SectionHeader()
    {
        InitializeComponent();
        // Each page owns a separate radio group, even while several pages stay loaded.
        BasicMode.GroupName = AdvancedMode.GroupName = Guid.NewGuid().ToString("N");
        ActionsPresenter.Visibility = Visibility.Collapsed;
        Loaded += (_, _) => RestoreMode();
    }

    private static void OnSectionChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((SectionHeader)sender).RestoreMode();

    private static void OnActionsChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var header = (SectionHeader)sender;
        header.ActionsPresenter.Visibility = args.NewValue is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RestoreMode()
    {
        if (BasicMode is null || string.IsNullOrEmpty(SectionKey)) return;
        _restoring = true;
        AdvancedMode.IsChecked = IsAdvanced;
        BasicMode.IsChecked = !IsAdvanced;
        _restoring = false;
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_restoring || string.IsNullOrEmpty(SectionKey)) return;
        ChromePreferences.Current.SetAdvanced(SectionKey, ReferenceEquals(sender, AdvancedMode));
        AutomationProperties.SetHelpText(this, ChromePreferences.Current.LastSaveSucceeded
            ? "View mode is remembered for this section."
            : "View mode changed for this session. The preference could not be saved.");
        ModeChanged?.Invoke(this, EventArgs.Empty);
    }
}
