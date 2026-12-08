namespace ForestRoute.Core.Exploration;

public enum DeleteRiskLevel { None, Application, Windows }

public sealed record DeleteRiskWarning(DeleteRiskLevel Level, string Message)
{
    public static readonly DeleteRiskWarning None = new(DeleteRiskLevel.None,
        "No known delete-risk warning. This does not mean the item is safe to delete.");
}

// Path-only heuristic: case-insensitive, whole-directory boundaries, no ACL reads or link resolution.
// Warnings describe possible damage, not a deletion permission or a claim that every file is essential.
public sealed class DeleteRiskClassifier
{
    private static readonly DeleteRiskWarning WindowsFiles = new(DeleteRiskLevel.Windows,
        "Can break Windows: deleting Windows files can stop Windows starting or working correctly.");
    private static readonly DeleteRiskWarning SystemStorage = new(DeleteRiskLevel.Windows,
        "Can break Windows: boot, recovery and system storage may be required to start or restore Windows.");
    private static readonly DeleteRiskWarning SystemMemory = new(DeleteRiskLevel.Windows,
        "Can break Windows: paging and hibernation files support system memory and power management.");
    private static readonly DeleteRiskWarning WindowsData = new(DeleteRiskLevel.Windows,
        "Can break Windows: this location contains Windows-managed shared data, settings or security information.");
    private static readonly DeleteRiskWarning ApplicationFiles = new(DeleteRiskLevel.Application,
        "May break an application: deleting installed program files can stop applications or shared components working. Use the application's uninstaller.");
    private static readonly DeleteRiskWarning ApplicationData = new(DeleteRiskLevel.Application,
        "May break an application: deleting shared application data can remove settings or stop applications working.");
    private static readonly DeleteRiskWarning OwnInstallation = new(DeleteRiskLevel.Application,
        "May break an application: this is ForestRoute's own installation folder. Deleting its files can stop ForestRoute working.");

    private static readonly string[] SystemDirectories = ["Boot", "EFI", "Recovery", "System Volume Information"];
    private static readonly string[] MemoryFiles = ["pagefile.sys", "hiberfil.sys", "swapfile.sys"];
    private static readonly string[] WindowsDataDirectories =
    [
        @"Microsoft\Windows", @"Microsoft\Windows Defender", @"Microsoft\Windows Defender Advanced Threat Protection",
        @"Microsoft\Crypto", @"Microsoft\SystemCertificates", @"Microsoft\Network", @"Microsoft\Search",
        @"Microsoft\Provisioning", @"Microsoft\Diagnosis", @"Microsoft\Wlansvc",
    ];

    private readonly string _windows, _programData, _installation;
    private readonly string[] _programFiles, _windowsData;

    public DeleteRiskClassifier() : this(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        AppContext.BaseDirectory,
        [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
         Environment.GetEnvironmentVariable("ProgramW6432") ?? ""])
    { }

    internal DeleteRiskClassifier(string windowsDirectory, string programDataDirectory,
        string installationDirectory, IEnumerable<string> programFilesDirectories)
    {
        _windows = Normalize(windowsDirectory);
        _programData = Normalize(programDataDirectory);
        _installation = Normalize(installationDirectory);
        string systemRoot = Path.GetPathRoot(_windows) ?? "";
        // ProgramFiles can point at (x86) in a 32-bit process. Keep both conventional roots
        // as well as the native ProgramW6432 / known-folder locations (including relocated ones).
        _programFiles = programFilesDirectories.Concat(systemRoot.Length == 0 ? [] :
                new[] { Path.Combine(systemRoot, "Program Files"), Path.Combine(systemRoot, "Program Files (x86)") })
            .Select(Normalize).Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _windowsData = _programData.Length == 0 ? [] :
            WindowsDataDirectories.Select(path => Path.Combine(_programData, path)).ToArray();
    }

    public DeleteRiskWarning Classify(string? path)
    {
        string normalized = Normalize(path);
        if (normalized.Length == 0) return DeleteRiskWarning.None;
        // The Windows tree includes System32, SysWOW64, WinSxS, DriverStore, Fonts and config.
        if (Within(normalized, _windows)) return WindowsFiles;

        string root = Path.GetPathRoot(normalized) ?? "";
        // Boot/recovery and paging files can live on a different drive. Do not infer these
        // local system locations merely from a folder name on an unrelated UNC share.
        if (root.Length == 3 && char.IsAsciiLetter(root[0]) && root[1] == ':')
        {
            if (SystemDirectories.Any(name => Within(normalized, Path.Combine(root, name)))) return SystemStorage;
            if (MemoryFiles.Any(name => Same(normalized, Path.Combine(root, name)))) return SystemMemory;
        }

        if (Same(normalized, _programData) || _windowsData.Any(directory => Within(normalized, directory)))
            return WindowsData;
        if (Within(normalized, _installation)) return OwnInstallation;
        if (_programFiles.Any(directory => Within(normalized, directory))) return ApplicationFiles;
        if (Within(normalized, _programData)) return ApplicationData;
        return DeleteRiskWarning.None;
    }

    private static bool Same(string path, string other) =>
        other.Length > 0 && string.Equals(path, other, StringComparison.OrdinalIgnoreCase);

    private static bool Within(string path, string directory) => directory.Length > 0 &&
        (Same(path, directory) || path.StartsWith(directory.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        path = ExplorerPaths.Display(path.Replace('/', '\\'));
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            path.IndexOfAny(['*', '?', '\0']) >= 0) return "";
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return ""; }
    }
}
