using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace ForestRoute.Core.Startup;

[SupportedOSPlatform("windows")]
public sealed class WindowsAppRegistry
{
    internal const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    internal static RegistryKey OpenHive(RegistryAddress address) => RegistryKey.OpenBaseKey(
        address.Machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser,
        address.View32 ? RegistryView.Registry32 : RegistryView.Registry64);
    internal static IEnumerable<(bool Machine, bool View32)> Views()
    {
        foreach (bool machine in new[] { false, true })
        {
            if (Environment.Is64BitOperatingSystem) yield return (machine, false);
            yield return (machine, true);
        }
    }

    public Inventory<InstalledApp> Read(CancellationToken token = default)
    {
        var apps = new List<InstalledApp>(); var issues = new List<string>();
        foreach (var (machine, view32) in Views())
        {
            var root = new RegistryAddress(machine, view32, UninstallKey);
            try
            {
                using var hive = OpenHive(root);
                using var key = hive.OpenSubKey(root.Key);
                if (key is null) continue;
                foreach (string name in key.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    var address = root with { Key = root.Key + "\\" + name };
                    try { if (ReadApp(address) is { } app) apps.Add(app); }
                    catch (Exception ex) when (StartupActions.IsActionError(ex)) { issues.Add($"{address}: {ex.Message}"); }
                }
            }
            catch (Exception ex) when (StartupActions.IsActionError(ex)) { issues.Add($"{root}: {ex.Message}"); }
        }
        // HKCU uninstall keys may be shared across registry views. Deduplicate only identical registrations.
        return new(apps.DistinctBy(a => (a.Address.Machine, a.Address.Key, a.Name, a.Version, a.InstallPath, a.OfficialCommand)).ToArray(), issues);
    }

    public InstalledApp? ReadApp(RegistryAddress address)
    {
        using var hive = OpenHive(address);
        using var key = hive.OpenSubKey(address.Key);
        if (key is null) return null;
        string[] names = ["DisplayName", "EstimatedSize", "InstallLocation", "Publisher", "DisplayVersion", "UninstallString",
            "QuietUninstallString", "SystemComponent", "ParentKeyName", "ReleaseType", "NoRemove"];
        return InstalledApps.ParseEntry(new(address, names.ToDictionary(n => n, n => key.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames))));
    }

    public static void StartOfficialCommand(OfficialCommand command)
    {
        if (!File.Exists(command.Executable)) throw new FileNotFoundException("The registered uninstaller no longer exists.", command.Executable);
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = command.Executable, Arguments = command.Arguments, UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(command.Executable)!
        });
        if (process is null) throw new InvalidOperationException("Windows did not report an uninstaller process.");
    }
}
