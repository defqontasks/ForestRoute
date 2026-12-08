using System.Runtime.Versioning;
using Microsoft.Win32;

namespace ForestRoute.Core.Startup;

[SupportedOSPlatform("windows")]
public sealed class WindowsStartupSources
{
    internal const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    internal const string DisabledRun = "ForestRouteDisabled";
    internal const string DisabledFolder = ".ForestRoute-disabled";
    private const FileAttributes UnsafeAttributes = FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    public Inventory<StartupItem> Read(CancellationToken token = default)
    {
        var items = new List<StartupItem>(); var issues = new List<string>();
        foreach (var (machine, view32) in WindowsAppRegistry.Views())
        {
            // The HKCU Run key is shared across WOW64 views; enumerate it once.
            if (!machine && Environment.Is64BitOperatingSystem && view32) continue;
            foreach (bool disabled in new[] { false, true })
            {
                var address = new RegistryAddress(machine, view32, RunKey + (disabled ? "\\" + DisabledRun : ""));
                try
                {
                    using var hive = WindowsAppRegistry.OpenHive(address);
                    using var key = hive.OpenSubKey(address.Key);
                    if (key is null) continue;
                    foreach (string name in key.GetValueNames())
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            var kind = key.GetValueKind(name);
                            items.AddRange(StartupSources.ParseRun([new(address with { ValueName = name }, value as string ?? "", (int)kind, disabled)]));
                        }
                        catch (Exception ex) when (StartupActions.IsActionError(ex)) { issues.Add($"{address} / {name}: {ex.Message}"); }
                    }
                }
                catch (Exception ex) when (StartupActions.IsActionError(ex)) { issues.Add($"{address}: {ex.Message}"); }
            }
        }
        foreach (bool common in new[] { false, true })
        {
            string root = Folder(common);
            if (string.IsNullOrEmpty(root)) { issues.Add($"{(common ? "Common" : "User")} Startup folder: Not available."); continue; }
            foreach (bool disabled in new[] { false, true })
            {
                string folder = disabled ? Path.Combine(root, DisabledFolder) : root;
                try { items.AddRange(ReadFolder(folder, common, disabled, token)); }
                catch (DirectoryNotFoundException) { /* A Startup folder need not have been created yet. */ }
                catch (Exception ex) when (StartupActions.IsActionError(ex)) { issues.Add($"{folder}: {ex.Message}"); }
            }
        }
        return new(items, issues);
    }

    internal static string Folder(bool common) => Environment.GetFolderPath(common ? Environment.SpecialFolder.CommonStartup : Environment.SpecialFolder.Startup);

    internal static IReadOnlyList<StartupItem> ReadFolder(string folder, bool common, bool disabled, CancellationToken token = default)
    {
        try { EnsureLocalFolder(folder); }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException) { return []; }
        var entries = new List<StartupFileEntry>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            token.ThrowIfCancellationRequested();
            if (file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            bool safe = (file.Attributes & UnsafeAttributes) == 0;
            entries.Add(new(file.FullName, common, disabled, safe ? file.Length : 0, file.LastWriteTimeUtc.Ticks, safe));
        }
        return StartupSources.ParseFiles(entries);
    }

    // The registration itself is moved, not the application's executable. Existing targets are never overwritten.
    internal static StartupActionResult ChangeRun(StartupItem item, bool enabled, string? fixtureRoot = null)
    {
        var address = item.Registry ?? throw new InvalidOperationException("Missing registry source.");
        string runRoot = fixtureRoot ?? RunKey;
        string expected = enabled ? runRoot + "\\" + DisabledRun : runRoot;
        if (address.Key != expected) return new(false, "The Run source is not supported. Nothing was changed.");
        using var hive = WindowsAppRegistry.OpenHive(address);
        using var source = hive.OpenSubKey(address.Key, true) ?? throw new IOException("The Run source no longer exists.");
        object? value = source.GetValue(address.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var kind = source.GetValueKind(address.ValueName);
        if (value is not string command || $"{(int)kind}\n{command}" != item.Fingerprint)
            return new(false, "The Run entry changed. Refresh and review it again.");
        string destination = enabled ? runRoot : runRoot + "\\" + DisabledRun;
        using var target = hive.CreateSubKey(destination, true);
        if (target.GetValueNames().Contains(address.ValueName, StringComparer.OrdinalIgnoreCase))
            return new(false, "A Run entry with this name already exists at the destination. Nothing was overwritten.");
        target.SetValue(address.ValueName, value, kind);
        target.Flush();
        // If deletion fails the preserved copy stays visible and neither command is lost. Report the failure.
        source.DeleteValue(address.ValueName, true);
        return new(true, enabled ? "Run registration restored. Windows Startup Apps settings and policies still apply." : "Run registration disabled and preserved for restoration. The running app was not stopped.");
    }

    internal static StartupActionResult ChangeFile(StartupItem item, bool enabled, string? fixtureRoot = null)
    {
        bool common = item.RequiresAdmin;
        string root = Path.GetFullPath(fixtureRoot ?? Folder(common));
        string disabledRoot = Path.Combine(root, DisabledFolder);
        string expectedRoot = enabled ? disabledRoot : root;
        string source = Path.GetFullPath(item.FilePath ?? throw new IOException("Missing Startup path."));
        if (!string.Equals(Path.GetDirectoryName(source), expectedRoot, StringComparison.OrdinalIgnoreCase))
            return new(false, "The item is outside its Startup source. Nothing was changed.");
        EnsureLocalFolder(root); EnsureLocalFolder(expectedRoot);
        var file = new FileInfo(source);
        if ((file.Attributes & UnsafeAttributes) != 0) return new(false, "Online-only items and links to other folders cannot be changed here.");
        if ($"{file.Length}|{file.LastWriteTimeUtc.Ticks}" != item.Fingerprint) return new(false, "The Startup item changed. Refresh and review it again.");
        string destinationRoot = enabled ? root : disabledRoot;
        Directory.CreateDirectory(destinationRoot);
        EnsureLocalFolder(destinationRoot);
        File.Move(source, Path.Combine(destinationRoot, file.Name), overwrite: false);
        return new(true, enabled ? "Startup item restored. Windows Startup Apps settings and policies still apply." : "Startup item disabled and preserved for restoration. No application files were deleted.");
    }

    private static void EnsureLocalFolder(string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException("Only local Startup folders are read.");
        for (DirectoryInfo? current = new(folder); current is not null; current = current.Parent)
            if ((File.GetAttributes(current.FullName) & UnsafeAttributes) != 0) throw new IOException("Startup folder is redirected, online-only, or unavailable.");
    }
}
