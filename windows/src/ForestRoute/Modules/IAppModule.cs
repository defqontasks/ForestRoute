using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Modules;

public interface IAppModule
{
    string Id { get; }
    string Title { get; }
    IconSource Icon { get; }
    FrameworkElement CreateView();
}
