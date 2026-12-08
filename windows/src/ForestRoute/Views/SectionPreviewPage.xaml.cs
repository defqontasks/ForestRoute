using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Views;

public sealed partial class SectionPreviewPage : Page
{
    private readonly Preview _preview;
    private sealed record Preview(string Title, string Subtitle, string Glyph, string Hero, string Basic, string Advanced);

    public SectionPreviewPage(string section)
    {
        InitializeComponent();
        _preview = section switch
        {
            "internet-booster" => new("Internet Booster", "Local network settings, explained without performance claims.", "\uE774", "Local network settings",
                "See your network configuration and understand DNS settings on this PC.",
                "Review DNS, proxy and adapter settings, with clear explanations of each local setting."),
            "privacy" => new("Privacy", "Offline preview only. Nothing is selected automatically.", "\uE83D", "Your browser data, in view",
                "Review local browser cache and history before choosing what to clean. Nothing will be preselected.",
                "Inspect browser data by type and location, with clear details about anything that could not be read."),
            _ => throw new ArgumentOutOfRangeException(nameof(section))
        };
        Header.Heading = _preview.Title;
        Header.Subtitle = _preview.Subtitle;
        Header.SectionKey = section;
        SectionIcon.Glyph = _preview.Glyph;
        PreviewTitle.Text = _preview.Hero;
        Header.ModeChanged += (_, _) => UpdatePreview();
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        ModeTitle.Text = Header.IsAdvanced ? "Advanced view" : "Basic view";
        PreviewDescription.Text = Header.IsAdvanced ? _preview.Advanced : _preview.Basic;
    }
}
