using System.ComponentModel;
using ForestRoute.Core.Exploration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI;

namespace ForestRoute.Views;

// Only constructed/updated on the dispatcher. Stable row objects preserve selection and focus.
public sealed class ExplorerRowViewModel(ExplorerRow row) : INotifyPropertyChanged
{
    public ExplorerRow Row { get; private set; } = row;
    public Brush RowBackground { get; private set; } = new SolidColorBrush(Colors.Transparent);
    public Brush KindBrush => (Brush)Application.Current.Resources[Row.IsDirectory ? "ForestFolder" : "ForestMuted"];
    public GridLength PercentWidth => new(Row.PercentOfParent, GridUnitType.Star);
    public GridLength RemainingWidth => new(100 - Row.PercentOfParent, GridUnitType.Star);
    public Thickness Indent => new(Math.Min(Row.Depth, 12) * 18, 0, 0, 0);
    public Visibility ExpanderVisibility => Row.IsDirectory ? Visibility.Visible : Visibility.Collapsed;
    public string Expander => Row.IsExpanded ? "\uE70D" : "\uE76C";
    public string ExpandLabel => $"{(Row.IsExpanded ? "Collapse" : "Expand")} {Row.Name}";
    public string KindGlyph => Row.IsDirectory ? "\uE8B7" : "\uE8A5";
    public string RiskGlyph => Row.DeleteRisk.Level switch
    {
        DeleteRiskLevel.Windows => "\uEA39", // Error badge: possible Windows damage.
        DeleteRiskLevel.Application => "\uE7BA", // Warning triangle: possible application damage.
        _ => "\uE738", // Neutral dash, never a green 'safe' check mark.
    };
    public Brush RiskBrush => (Brush)Application.Current.Resources[Row.DeleteRisk.Level switch
    {
        DeleteRiskLevel.Windows => "ForestDanger",
        DeleteRiskLevel.Application => "ForestAmber",
        _ => "ForestMuted",
    }];
    public string RiskToolTip => Row.DeleteRisk.Message;
    public string ToolTip => string.IsNullOrEmpty(Row.Detail) ? Row.Path : $"{Row.Path}\n{Row.Detail}";
    public event PropertyChangedEventHandler? PropertyChanged;
    public override string ToString() => Row.Name;

    public void Update(ExplorerRow row, int index = 0)
    {
        Row = row;
        RowBackground = new SolidColorBrush(index % 2 == 1 ? ColorHelper.FromArgb(90, 34, 56, 67) : Colors.Transparent);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
