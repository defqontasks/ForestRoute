namespace ForestRoute.Core.Leftovers;

public sealed record UninstallLocation(string Hive, string Key)
{
    public static IReadOnlyList<UninstallLocation> All { get; } = Array.AsReadOnly(new[]
    {
        new UninstallLocation("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        new UninstallLocation("HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        new UninstallLocation("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
    });
    public override string ToString() => $"{Hive}\\{Key}";
}

public sealed record InstalledApplication(string KeyName, string DisplayName = "", string Publisher = "",
    string InstallLocation = "", string DisplayIcon = "", string UninstallString = "");

public sealed record UninstallRead(IReadOnlyList<InstalledApplication> Applications, string? Error = null);

public interface IUninstallRegistry
{
    UninstallRead Read(UninstallLocation location, CancellationToken cancellationToken);
}

public sealed record LeftoverRoot(string Path, string Label, bool ProtectPackageNames = false);
public sealed record LeftoverEntry(string Name, FileAttributes Attributes, DateTime LastWriteUtc)
{
    public bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
}

public sealed record LeftoverDirectory(bool Exists, FileAttributes Attributes, DateTime LastWriteUtc,
    IReadOnlyList<LeftoverEntry> Entries, string? Error = null);

public interface ILeftoverFileSystem
{
    // Metadata only; must not resolve links, read file contents, or silently ignore inaccessible items.
    LeftoverDirectory ReadDirectory(string path, CancellationToken cancellationToken);
}

public sealed record LeftoverCandidate(string Name, string Path, string Location, string Confidence, string Reason);
public sealed record LeftoverProgress(int FoldersChecked, string Location);
public sealed record LeftoverScanResult(IReadOnlyList<LeftoverCandidate> Candidates,
    IReadOnlyList<string> Warnings, int InstalledEntries, int FoldersChecked, bool InventoryComplete);
