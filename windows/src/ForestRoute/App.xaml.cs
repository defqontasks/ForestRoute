using ForestRoute.Modules;
using ForestRoute.Core.Temperatures;
using Microsoft.UI.Xaml;

namespace ForestRoute;

public partial class App : Application
{
    private Window? _window;
    internal TemperatureService Temperatures { get; } = WindowsTemperatureEnvironment.CreateService();
    private bool _closing, _sensorsClosed;

    public App()
    {
        InitializeComponent();
    }

    internal void CloseForRestart() => _window?.Close();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var modules = new ModuleRegistry();
        modules.Register(new ExplorerModule());
        modules.Register(new LeftoversModule());

        _window = new MainWindow(modules);
        _window.AppWindow.Closing += async (_, closing) =>
        {
            if (_sensorsClosed) return;
            closing.Cancel = true;
            if (_closing) return;
            _closing = true;
            await Temperatures.DisposeAsync();
            _sensorsClosed = true;
            _window.Close();
        };
        _window.Activate();
    }
}
