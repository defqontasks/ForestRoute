using System.Text.RegularExpressions;

namespace ForestRoute.Core.Leftovers;

/// <summary>Read-only, deliberately conservative evidence gathering. Absence is never proof of uninstall.</summary>
public sealed class LeftoverScanner(IUninstallRegistry registry, ILeftoverFileSystem fileSystem,
    IReadOnlyList<LeftoverRoot> roots, TimeProvider? timeProvider = null)
{
    private const int MaximumDepth = 6, MaximumEntriesPerFolder = 4000, MaximumScanEntries = 100000;
    private static readonly TimeSpan MinimumAge = TimeSpan.FromDays(90);
    private static readonly Regex RemnantSuffix = new(
        @"[\s._-]+(?:installer[\s._-]+cache|setup[\s._-]+cache|cache|installer|setup|uninstalled|remnants|old)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> SharedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "WindowsApps", "ModifiableWindowsApps", "Packages", "Package Cache",
        "Common Files", "Windows Kits", "Windows Defender", "Windows Mail", "Windows Media Player",
        "Windows NT", "Windows Photo Viewer", "Windows Security", "WindowsPowerShell", "Internet Explorer",
        "MSBuild", "Reference Assemblies", "dotnet", "NVIDIA Corporation", "Intel", "AMD", "Drivers",
        "Applications", "Programs", "Startup", "Administrative Tools", "Accessories", "System Tools",
        "Temp", "Cache", "Caches", "Installer", "Installers", "Setup", "Logs", "CrashDumps", "ConnectedDevicesPlatform",
        "Application Data", "Desktop", "Documents", "Start Menu", "Templates", "Favorites", "History",
        "Comms", "D3DSCache", "Downloaded Installations", "Application Cache", "Downloads", "Software",
        "SquirrelTemp", "TempState", "IsolatedStorage", "Publishers", "Fonts", "Backup", "Backups",
    };
    private static readonly HashSet<string> ResidualExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".log", ".txt", ".json", ".xml", ".ini", ".cfg", ".config", ".dat", ".db", ".sqlite", ".bak", ".tmp", ".cache" };
    private static readonly HashSet<string> RunnableExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".jar", ".sys" };
    private static readonly HashSet<string> InstallerExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".msi", ".msp", ".cab" };

    private sealed record Evidence(LeftoverRoot Root, string Name, string Path, string Identity, bool ExplicitRemnant,
        bool Complete, bool ResidualOnly, bool HasExecutable, DateTime LastWriteUtc, IReadOnlyList<string> ExecutableNames);

    public LeftoverScanResult Scan(CancellationToken cancellationToken = default, IProgress<LeftoverProgress>? progress = null)
    {
        var warnings = new List<string>();
        var apps = new List<InstalledApplication>();
        foreach (var location in UninstallLocation.All)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = registry.Read(location, cancellationToken);
            apps.AddRange(read.Applications);
            if (read.Error is not null) warnings.Add(read.Error);
        }
        if (warnings.Count > 0) return new([], warnings, apps.Count, 0, false);

        var installedNames = apps.SelectMany(app => new[] { app.KeyName, app.DisplayName, app.Publisher })
            .Select(NormalizeName).Where(name => name.Length >= 3).Distinct().ToList();
        var installedPaths = apps.SelectMany(app => new[] { app.InstallLocation, CommandDirectory(app.DisplayIcon),
                CommandDirectory(app.UninstallString) }).Select(NormalizePath).Where(path => path.Length > 0).ToArray();
        var evidence = new List<Evidence>();
        int totalEntries = 0;
        bool inventoryComplete = true;
        foreach (var root in roots.DistinctBy(root => NormalizePath(root.Path), StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new(evidence.Count, root.Label));
            var listing = fileSystem.ReadDirectory(root.Path, cancellationToken);
            if (listing.Error is not null || (listing.Attributes & WindowsLeftoverFileSystem.UnsafeAttributes) != 0)
            {
                warnings.Add($"{root.Label}: {listing.Error ?? "root is linked, offline or system-protected"}; results withheld.");
                inventoryComplete = false;
                continue;
            }
            if (!listing.Exists) continue;
            if (root.ProtectPackageNames)
            {
                // Store apps need not have uninstall entries. Package-family folders are a veto only:
                // even stale package data protects an app, and package contents are never inspected.
                var packages = fileSystem.ReadDirectory(Path.Combine(root.Path, "Packages"), cancellationToken);
                if (packages.Error is not null || (packages.Attributes & WindowsLeftoverFileSystem.UnsafeAttributes) != 0)
                {
                    warnings.Add("Store app folder names could not be checked; results withheld.");
                    inventoryComplete = false;
                }
                installedNames.AddRange(packages.Entries.Where(entry => entry.IsDirectory)
                    .Select(entry => NormalizeName(entry.Name)).Where(name => name.Length >= 3));
            }
            foreach (var entry in listing.Entries.Where(entry => entry.IsDirectory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++totalEntries > MaximumScanEntries) { inventoryComplete = false; break; }
                if (IsShared(entry.Name)) continue;
                string path = Path.Combine(root.Path, entry.Name);
                string identity = NormalizeName(RemnantSuffix.Replace(entry.Name, ""));
                if (identity.Length < 4) continue;
                bool explicitRemnant = RemnantSuffix.IsMatch(entry.Name);
                // Protect both ancestors and descendants of a registered install, plus name/publisher aliases.
                if (IsInstalled(identity, path)) continue;
                evidence.Add(Inspect(root, entry, path, identity, explicitRemnant));
                if (evidence.Count % 10 == 0) progress?.Report(new(evidence.Count, root.Label));
                if (totalEntries > MaximumScanEntries) { inventoryComplete = false; break; }
            }
            if (totalEntries > MaximumScanEntries) break;
        }

        if (!inventoryComplete)
        {
            warnings.Add("The folder inventory is incomplete. No suggestions are shown; retry when all roots are readable.");
            return new([], warnings, apps.Count, evidence.Count, false);
        }

        // Portable and Store apps may have no uninstall entry. Any executable footprint, uncertain subtree,
        // or recent related folder vetoes ALL matching candidates, including branded caches elsewhere.
        DateTime cutoff = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime - MinimumAge;
        var protectedNames = evidence.Where(item => !item.Complete || !item.ResidualOnly || item.HasExecutable || item.LastWriteUtc > cutoff)
            .SelectMany(item => item.ExecutableNames.Append(item.Identity)).ToArray();
        var candidates = new List<LeftoverCandidate>();
        foreach (var item in evidence)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!item.Complete || !item.ResidualOnly || item.HasExecutable || item.LastWriteUtc > cutoff ||
                IsInstalled(item.Identity, item.Path) ||
                protectedNames.Any(name => Related(item.Identity, name))) continue;
            bool corroborated = evidence.Any(other => other != item && other.Complete && other.ResidualOnly &&
                other.LastWriteUtc <= cutoff && other.Identity == item.Identity &&
                !Overlaps(other.Root.Path, item.Root.Path));
            if (!item.ExplicitRemnant && !corroborated) continue;
            string clue = item.ExplicitRemnant ? "App-specific installer/cache or remnant folder name" :
                "Matching residual folders in separate application locations";
            candidates.Add(new(item.Name, item.Path, item.Root.Label, "Possible leftover",
                $"{clue}; no matching uninstall name, publisher or installation path in the three registry locations. " +
                "Only empty folders or residual data were found, with no changes in at least 90 days. " +
                "This is a heuristic: portable or Store apps and retained settings may still use it."));
        }
        return new(candidates.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray(), warnings, apps.Count, evidence.Count, true);

        bool IsInstalled(string identity, string path) => installedNames.Any(name => Related(identity, name)) ||
            installedPaths.Any(installed => Overlaps(path, installed));

        Evidence Inspect(LeftoverRoot root, LeftoverEntry top, string path, string identity, bool explicitRemnant)
        {
            bool complete = true, residualOnly = true, executable = false;
            DateTime newest = top.LastWriteUtc;
            var executableNames = new HashSet<string>();
            var pending = new Stack<(string Path, int Depth)>();
            pending.Push((path, 0));
            int entries = 0;
            while (pending.TryPop(out var current))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = fileSystem.ReadDirectory(current.Path, cancellationToken);
                if (!directory.Exists || directory.Error is not null ||
                    (directory.Attributes & WindowsLeftoverFileSystem.UnsafeAttributes) != 0)
                { complete = false; break; }
                if (directory.LastWriteUtc > newest) newest = directory.LastWriteUtc;
                foreach (var child in directory.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++entries > MaximumEntriesPerFolder || ++totalEntries > MaximumScanEntries)
                    { complete = false; break; }
                    if ((child.Attributes & WindowsLeftoverFileSystem.UnsafeAttributes) != 0)
                    { complete = false; break; }
                    if (child.LastWriteUtc > newest) newest = child.LastWriteUtc;
                    if (child.IsDirectory)
                    {
                        if (current.Depth >= MaximumDepth) { complete = false; break; }
                        pending.Push((Path.Combine(current.Path, child.Name), current.Depth + 1));
                    }
                    else
                    {
                        string extension = Path.GetExtension(child.Name);
                        if (RunnableExtensions.Contains(extension))
                        {
                            executable = true;
                            executableNames.Add(NormalizeName(Path.GetFileNameWithoutExtension(child.Name)));
                        }
                        // Shortcuts and unknown files are ambiguous; do not assume a missing target.
                        if (!ResidualExtensions.Contains(extension) && !(explicitRemnant && InstallerExtensions.Contains(extension)))
                            residualOnly = false;
                    }
                }
                if (!complete) break;
            }
            if (!complete) warnings.Add($"Skipped {path}: unreadable, linked, changed or beyond inspection limits.");
            return new(root, top.Name, path, identity, explicitRemnant, complete, residualOnly, executable, newest,
                executableNames.Where(name => name.Length >= 3).ToArray());
        }
    }

    private static bool IsShared(string name)
    {
        string identity = RemnantSuffix.Replace(name, "");
        return SharedNames.Contains(name) || name.StartsWith('.') || name.StartsWith('$') ||
            Guid.TryParse(identity, out _) || !identity.Any(char.IsLetter) ||
            SharedNames.Any(shared => NormalizeName(identity) == NormalizeName(shared));
    }

    private static string NormalizeName(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    // Deliberately broad: Codex / OpenAI Codex / Codex 1.2, vendor suites and punctuation variants protect one another.
    private static bool Related(string left, string right) => left.Length >= 3 && right.Length >= 3 &&
        (left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal));

    private static bool Overlaps(string left, string right)
    {
        left = NormalizePath(left); right = NormalizePath(right);
        return left.Length > 0 && right.Length > 0 && (left.Equals(right, StringComparison.OrdinalIgnoreCase) ||
            left.StartsWith(right + '\\', StringComparison.OrdinalIgnoreCase) || right.StartsWith(left + '\\', StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizePath(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')).Replace('/', '\\');
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
        if (!Path.IsPathFullyQualified(path)) return "";
        try { return Path.GetFullPath(path).TrimEnd('\\'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return ""; }
    }

    private static string CommandDirectory(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"')) command = command.Split('"').ElementAtOrDefault(1) ?? "";
        else
        {
            var executable = Regex.Match(command, @"^.+?\.(?:exe|dll|ico)(?=\s|,|$)", RegexOptions.IgnoreCase);
            if (!executable.Success) return "";
            command = executable.Value;
        }
        return Path.GetDirectoryName(NormalizePath(command)) ?? "";
    }
}
