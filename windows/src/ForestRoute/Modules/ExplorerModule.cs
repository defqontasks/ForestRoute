using ForestRoute.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Modules;

public sealed class ExplorerModule : IAppModule
{
    public string Id => "explorer";
    public string Title => "Explorer";
    public IconSource Icon => new SymbolIconSource { Symbol = Symbol.Folder };
    public FrameworkElement CreateView() => new ExplorerPage();
}
