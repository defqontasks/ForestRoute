using ForestRoute.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Modules;

public sealed class LeftoversModule : IAppModule
{
    public string Id => "leftovers";
    public string Title => "Leftovers";
    public IconSource Icon => new SymbolIconSource { Symbol = Symbol.Folder };
    public FrameworkElement CreateView() => new LeftoversPage();
}
