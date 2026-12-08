using System.Globalization;

namespace ForestRoute.Core.Startup;

public sealed record Inventory<T>(IReadOnlyList<T> Items, IReadOnlyList<string> Issues);
public sealed record RegistryAddress(bool Machine, bool View32, string Key, string ValueName = "")
{
    public override string ToString() => $"{(Machine ? "HKLM" : "HKCU")}\\{Key}" + (View32 ? " (32-bit)" : " (64-bit)");
}

public sealed record UninstallEntry(RegistryAddress Address, IReadOnlyDictionary<string, object?> Values);

public sealed record InstalledApp(RegistryAddress Address, string Name, long? SizeBytes, string InstallPath,
    string Publisher, string Version, string OfficialCommand, bool Quiet)
{
    public string SizeText => SizeBytes is { } size ? FormatSize(size) : "Not available";
    public string PathText => string.IsNullOrWhiteSpace(InstallPath) ? "Not available" : InstallPath;
    public string LastUsedText => "Not available"; // ARP does not record a reliable last-used time.
    public static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / (1024d * 1024 * 1024):0.##} GB" : $"{bytes / (1024d * 1024):0.##} MB";
}

public enum AppSort { SizeDescending, SizeAscending, Name, Publisher }

public static class InstalledApps
{
    public static IReadOnlyList<InstalledApp> Parse(IEnumerable<UninstallEntry> entries) => entries
        .Select(ParseEntry).OfType<InstalledApp>().DistinctBy(a => a.Address).ToArray();

    public static InstalledApp? ParseEntry(UninstallEntry entry)
    {
        string Text(string name) => entry.Values.GetValueOrDefault(name) as string ?? "";
        var name = Text("DisplayName").Trim();
        // Match Windows' public app list: hidden components and child updates are not applications.
        if (name.Length == 0 || Number(entry.Values.GetValueOrDefault("SystemComponent")) == 1 ||
            Text("ParentKeyName").Length > 0 || Text("ReleaseType") is "Update" or "Hotfix" or "Security Update") return null;
        long? kb = Number(entry.Values.GetValueOrDefault("EstimatedSize"));
        long? size = kb is > 0 and <= long.MaxValue / 1024 ? kb * 1024 : null;
        string command = Text("UninstallString").Trim();
        bool quiet = command.Length == 0 && !string.IsNullOrWhiteSpace(Text("QuietUninstallString"));
        if (quiet) command = Text("QuietUninstallString").Trim();
        if (Number(entry.Values.GetValueOrDefault("NoRemove")) == 1) command = "";
        return new(entry.Address, name, size, Text("InstallLocation"), Text("Publisher"), Text("DisplayVersion"), command, quiet);
    }

    private static long? Number(object? value) => value switch
    {
        int n => unchecked((uint)n), uint n => n, long n => n,
        string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) => n,
        _ => null
    };

    public static IReadOnlyList<InstalledApp> Query(IEnumerable<InstalledApp> apps, string filter, AppSort sort)
    {
        filter = filter.Trim();
        var query = apps.Where(a => a.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            a.InstallPath.Contains(filter, StringComparison.OrdinalIgnoreCase) || a.Publisher.Contains(filter, StringComparison.OrdinalIgnoreCase));
        return (sort switch
        {
            AppSort.SizeAscending => query.OrderBy(a => a.SizeBytes is null).ThenBy(a => a.SizeBytes),
            AppSort.Name => query.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase),
            AppSort.Publisher => query.OrderBy(a => a.Publisher, StringComparer.OrdinalIgnoreCase),
            _ => query.OrderBy(a => a.SizeBytes is null).ThenByDescending(a => a.SizeBytes)
        }).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

public enum StartupKind { Run, StartupFolder, ScheduledTask, Service }
public sealed record StartupItem(string Id, string Name, StartupKind Kind, string Location, string Command,
    bool? Enabled, bool RequiresAdmin, string Fingerprint, RegistryAddress? Registry = null,
    string? FilePath = null, string? StartMode = null, string? RuntimeStatus = null)
{
    public string StatusText => Kind == StartupKind.Service ? $"{StartMode ?? "Not available"} · {RuntimeStatus ?? "Not available"}"
        : Enabled is null ? "Unknown" : Enabled.Value ? Kind is StartupKind.Run or StartupKind.StartupFolder ? "Registered" : "Enabled" : "Disabled";
    public string PathText => string.IsNullOrWhiteSpace(Command) ? "Not available" : Command;
    public string ActionText => Enabled is null ? "Unavailable" : Enabled.Value ? "Disable…" : "Enable…";
    public string ChangeDescription(bool enabled) => Kind switch
    {
        StartupKind.Run => enabled
            ? "Restore the saved Run registry value. Windows Startup Apps settings or policy may still block it. No program will be started."
            : "Move this Run registry value into its ForestRouteDisabled subkey, preserving the exact command and value type for restoration. The running app will not be stopped.",
        StartupKind.StartupFolder => enabled
            ? "Move the saved item back into its Startup folder. Windows Startup Apps settings or policy may still block it. The item will not be opened now."
            : "Move only this Startup item into the .ForestRoute-disabled subfolder so it no longer launches from the Startup folder. Application files will not be deleted or changed.",
        StartupKind.ScheduledTask => $"{(enabled ? "Enable" : "Disable")} this scheduled task, including all its triggers. Any running instance will continue. Tasks can have triggers in addition to logon or startup.",
        _ => enabled
            ? "Change this service's start mode to Manual. It will not be started now or set to Automatic. Other Windows features may depend on this service."
            : $"Change this service's start mode from {StartMode} to Disabled. It will not be stopped now. Windows or other apps may stop working after restart. Enabling here later sets Manual; it does not restore Automatic."
    };
}

public sealed record RunEntry(RegistryAddress Address, string Command, int ValueKind, bool Disabled);
public sealed record StartupFileEntry(string Path, bool Common, bool Disabled, long Length, long ModifiedTicks, bool Supported = true);

public static class StartupSources
{
    public static IReadOnlyList<StartupItem> ParseRun(IEnumerable<RunEntry> entries) => entries.Select(e => new StartupItem(
        $"{e.Address}|{e.Address.ValueName}|{e.Disabled}", e.Address.ValueName.Length == 0 ? "(Default)" : e.Address.ValueName,
        StartupKind.Run, $"{(e.Address.Machine ? "Machine" : "User")} Run · {(e.Address.View32 ? "32" : "64")}-bit",
        e.Command, string.IsNullOrWhiteSpace(e.Command) || e.ValueKind is not (1 or 2) ? null : !e.Disabled,
        e.Address.Machine, $"{e.ValueKind}\n{e.Command}", e.Address)).ToArray();

    public static IReadOnlyList<StartupItem> ParseFiles(IEnumerable<StartupFileEntry> entries) => entries.Select(e => new StartupItem(
        e.Path, System.IO.Path.GetFileName(e.Path), StartupKind.StartupFolder, e.Common ? "Common Startup folder" : "User Startup folder",
        e.Path, e.Supported ? !e.Disabled : null, e.Common, $"{e.Length}|{e.ModifiedTicks}", FilePath: e.Path)).ToArray();
}
