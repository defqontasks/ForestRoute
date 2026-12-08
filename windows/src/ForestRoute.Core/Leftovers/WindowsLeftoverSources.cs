using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace ForestRoute.Core.Leftovers;

[SupportedOSPlatform("windows")]
public sealed class WindowsUninstallRegistry : IUninstallRegistry
{
    public UninstallRead Read(UninstallLocation location, CancellationToken cancellationToken)
    {
        var applications = new List<InstalledApplication>();
        try
        {
            // Explicit native view: the second location already contains WOW6432Node.
            // Do not apply Registry32 redirection to that path a second time.
            using var hive = RegistryKey.OpenBaseKey(location.Hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser,
                Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
            using var uninstall = hive.OpenSubKey(location.Key, writable: false);
            if (uninstall is null) return new(applications);
            foreach (string name in uninstall.GetSubKeyNames())
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var entry = uninstall.OpenSubKey(name, writable: false);
                // A disappearing/unreadable entry makes absence unsafe to infer.
                if (entry is null) return new(applications, $"Uninstall entry changed while reading {location}.");
                string Value(string key) => entry.GetValue(key) as string ?? "";
                // Keep system components, updates and entries without a DisplayName too.
                applications.Add(new(name, Value("DisplayName"), Value("Publisher"), Value("InstallLocation"),
                    Value("DisplayIcon"), Value("UninstallString")));
            }
            return new(applications);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return new(applications, $"Cannot completely read {location}: {ex.Message}");
        }
    }
}

public sealed class WindowsLeftoverFileSystem : ILeftoverFileSystem
{
    public const int MaximumEntriesPerDirectory = 2000;
    internal const FileAttributes UnsafeAttributes = FileAttributes.ReparsePoint | FileAttributes.Offline |
        FileAttributes.System | (FileAttributes)0x40000 | (FileAttributes)0x400000; // recall-on-open/data-access

    public LeftoverDirectory ReadDirectory(string path, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = new DirectoryInfo(path);
            // File.GetAttributes throws for missing paths. DirectoryInfo.Attributes can return -1,
            // while Exists hides access errors; neither can safely distinguish missing from denied here.
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & UnsafeAttributes) != 0)
                return new(true, attributes, directory.LastWriteTimeUtc, []);
            var entries = new List<LeftoverEntry>();
            foreach (var item in directory.EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0,
                ReturnSpecialDirectories = false,
            }))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entries.Count >= MaximumEntriesPerDirectory)
                    return new(true, attributes, directory.LastWriteTimeUtc, entries, "Directory entry limit reached.");
                entries.Add(new(item.Name, item.Attributes, item.LastWriteTimeUtc));
            }
            return new(true, attributes, directory.LastWriteTimeUtc, entries);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            return new(false, 0, default, []);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return new(false, 0, default, [], ex.Message);
        }
    }
}

public static class WindowsLeftoverRoots
{
    public static IReadOnlyList<LeftoverRoot> Create()
    {
        var roots = new List<LeftoverRoot>
        {
            new(@"C:\Program Files", "Program Files"),
            new(@"C:\Program Files (x86)", "Program Files (x86)"),
            new(@"C:\ProgramData", "ProgramData"),
        };
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files");
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files (x86)");
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProgramData");
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Roaming AppData");
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(local, "Local AppData", protectPackageNames: true);
        if (local.Length > 0) Add(Path.Combine(local, "Programs"), "User programs");
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Shared Start Menu");
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "User Start Menu");
        return roots.DistinctBy(root => root.Path, StringComparer.OrdinalIgnoreCase).ToArray();

        void Add(string path, string label, bool protectPackageNames = false)
        {
            if (!string.IsNullOrWhiteSpace(path)) roots.Add(new(path, label, protectPackageNames));
        }
    }
}
