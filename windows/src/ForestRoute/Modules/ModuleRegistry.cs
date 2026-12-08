using System.Collections.ObjectModel;

namespace ForestRoute.Modules;

/// <summary>Modules register at startup, before the shell creates its tabs.</summary>
public sealed class ModuleRegistry
{
    private readonly List<IAppModule> _modules = [];

    public ModuleRegistry()
    {
        Modules = _modules.AsReadOnly();
    }

    public ReadOnlyCollection<IAppModule> Modules { get; }

    public void Register(IAppModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(module.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(module.Title);

        if (_modules.Any(existing => StringComparer.OrdinalIgnoreCase.Equals(existing.Id, module.Id)))
        {
            throw new ArgumentException($"A module with ID '{module.Id}' is already registered.", nameof(module));
        }

        _modules.Add(module);
    }
}
