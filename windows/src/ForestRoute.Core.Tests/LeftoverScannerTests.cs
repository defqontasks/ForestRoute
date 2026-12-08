using ForestRoute.Core.Leftovers;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class LeftoverScannerTests
{
    [Fact]
    public void ReadsExactlyTheThreeUninstallLocationsAndKeepsHiddenOrUnnamedEntries()
    {
        var fixture = new Fixture();
        foreach (var location in UninstallLocation.All)
            fixture.Registry.Values[location] = new([new("Codex")]);
        fixture.Folder(0, "Codex cache");

        var result = fixture.Scan();

        Assert.Equal(new[]
        {
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        }, fixture.Registry.Reads.Select(location => location.ToString()));
        Assert.Equal(3, result.InstalledEntries);
        Assert.True(result.InventoryComplete);
        Assert.Empty(result.Candidates);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void InstalledCodexInAnyHiveProtectsItsDataAndInstallerCaches(int registryIndex)
    {
        var fixture = new Fixture();
        fixture.Registry.Values[UninstallLocation.All[registryIndex]] = new([new("{ABC}", "OpenAI Codex 1.2 (x64)", "OpenAI")]);
        foreach (int root in Enumerable.Range(0, fixture.Roots.Length)) fixture.Folder(root, "codex");
        fixture.Folder(2, "Codex-installer-cache");

        Assert.Empty(fixture.Scan().Candidates);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void ListsOldAppSpecificInstallerCacheInEachRequestedLocation(int rootIndex)
    {
        var fixture = new Fixture();
        string path = fixture.Folder(rootIndex, "Retired Studio Installer Cache");
        fixture.File(path, "payload.msi");

        var candidate = Assert.Single(fixture.Scan().Candidates);

        Assert.Equal(path, candidate.Path);
        Assert.Equal("Possible leftover", candidate.Confidence);
        Assert.Contains("90 days", candidate.Reason);
        Assert.Contains("no matching uninstall", candidate.Reason);
        Assert.Contains("heuristic", candidate.Reason);
    }

    [Fact]
    public void MissingRegistryEntryAloneIsInsufficientButMatchingOldResidualFoldersAreListed()
    {
        var fixture = new Fixture();
        string data = fixture.Folder(2, "Retired Studio");
        fixture.File(data, "settings.json");
        Assert.Empty(fixture.Scan().Candidates);

        fixture.Folder(3, "retired-studio");
        var result = fixture.Scan();

        Assert.Equal(2, result.Candidates.Count);
        Assert.All(result.Candidates, candidate => Assert.Contains("separate application locations", candidate.Reason));
    }

    [Theory]
    [InlineData("Publisher")]
    [InlineData("InstallLocation")]
    [InlineData("DisplayIcon")]
    [InlineData("UninstallString")]
    public void AlternateRegistryIdentityAndPathsProtectFolders(string field)
    {
        var fixture = new Fixture();
        string folder = fixture.Folder(0, "Acme Tools cache");
        InstalledApplication app = field switch
        {
            "Publisher" => new("random-key", "Editor", Publisher: "Acme Tools Ltd."),
            "InstallLocation" => new("random-key", "Editor", InstallLocation: folder + @"\bin"),
            "DisplayIcon" => new("random-key", "Editor", DisplayIcon: $"\"{folder}\\bin\\editor.exe\",0"),
            _ => new("random-key", "Editor", UninstallString: folder + @"\bin\uninstall.exe /quiet"),
        };
        fixture.Registry.Values[UninstallLocation.All[0]] = new([app]);

        Assert.Empty(fixture.Scan().Candidates);
    }

    [Fact]
    public void InstallPathComparisonUsesDirectoryBoundariesAndNormalizesCaseAndExtendedPaths()
    {
        var fixture = new Fixture();
        string protectedFolder = fixture.Folder(0, "Acme cache");
        string unrelated = fixture.Folder(0, "Acme cache backup-cache");
        fixture.Registry.Values[UninstallLocation.All[0]] = new([new("opaque-key", InstallLocation: @"\\?\C:\PROGRAM FILES\ACME CACHE\")]);

        Assert.Equal(unrelated, Assert.Single(fixture.Scan().Candidates).Path);
        Assert.DoesNotContain(fixture.Scan().Candidates, candidate => candidate.Path == protectedFolder);
    }

    [Theory]
    [InlineData(".exe")] [InlineData(".dll")] [InlineData(".cmd")] [InlineData(".ps1")]
    public void ExecutablesProtectPortableAppsAndRelatedCachesWithoutRegistryEntries(string extension)
    {
        var fixture = new Fixture();
        string portable = fixture.Folder(7, "OpenAI Tools");
        fixture.File(portable, "Codex" + extension);
        fixture.Folder(3, "Codex");
        fixture.Folder(4, "Codex cache");

        Assert.Empty(fixture.Scan().Candidates);
    }

    [Theory]
    [InlineData("settings.json")] [InlineData("nested")]
    public void RecentRelatedDataVetoesEvenOldCaches(string recentName)
    {
        var fixture = new Fixture();
        string data = fixture.Folder(3, "Codex");
        fixture.Folder(4, "Codex cache");
        if (recentName == "nested") fixture.Child(data, "nested", modified: fixture.Now.UtcDateTime);
        else fixture.File(data, recentName, modified: fixture.Now.UtcDateTime);

        Assert.Empty(fixture.Scan().Candidates);
    }

    [Theory]
    [InlineData("Cache")] [InlineData("Package Cache")] [InlineData("Microsoft")]
    [InlineData("Common Files")] [InlineData("Temp")] [InlineData("Installer")]
    [InlineData("WindowsApps")] [InlineData("Packages")] [InlineData("Microsoft cache")]
    [InlineData("{6B41BADE-0957-492B-8910-7971C7F87039}")]
    [InlineData("{6B41BADE-0957-492B-8910-7971C7F87039} cache")]
    [InlineData("123456 installer")] [InlineData("Setup Cache")]
    public void SharedSystemAndUnattributedFoldersAreNeverSuggested(string name)
    {
        var fixture = new Fixture();
        fixture.Folder(2, name);
        fixture.Folder(4, name);

        Assert.Empty(fixture.Scan().Candidates);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void IncompleteRegistryFailsClosedEvenIfOtherHivesSucceed(int registryIndex)
    {
        var fixture = new Fixture();
        fixture.Registry.Values[UninstallLocation.All[registryIndex]] = new([], "Access denied in fixture registry");
        fixture.Folder(2, "RetiredApp cache");

        var result = fixture.Scan();

        Assert.False(result.InventoryComplete);
        Assert.Empty(result.Candidates);
        Assert.Contains(result.Warnings, warning => warning.Contains("Access denied"));
        Assert.Empty(fixture.FileSystem.Reads);
    }

    [Fact]
    public void UnreadableRootWithholdsResultsButMissingOptionalRootIsAllowed()
    {
        var fixture = new Fixture();
        fixture.Folder(2, "RetiredApp cache");
        fixture.FileSystem.Directories.Remove(fixture.Roots[1].Path);
        Assert.Single(fixture.Scan().Candidates);
        fixture.FileSystem.Directories[fixture.Roots[1].Path] = new(false, 0, default, [], "Access denied");

        var result = fixture.Scan();
        Assert.False(result.InventoryComplete);
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public void UnreadableOrDisappearingSiblingProtectsSameAppWhileUnrelatedCandidateRemains()
    {
        var fixture = new Fixture();
        string inaccessible = fixture.Folder(0, "Codex");
        fixture.FileSystem.Directories[inaccessible] = new(false, 0, default, [], "Access denied");
        fixture.Folder(4, "Codex cache");
        string expected = fixture.Folder(2, "RetiredStudio cache");

        var result = fixture.Scan();
        Assert.Equal(expected, Assert.Single(result.Candidates).Path);
        Assert.Single(result.Warnings);

        fixture.FileSystem.Directories.Remove(inaccessible);
        Assert.Equal(expected, Assert.Single(fixture.Scan().Candidates).Path);
    }

    [Theory]
    [InlineData(FileAttributes.ReparsePoint)]
    [InlineData(FileAttributes.Offline)]
    [InlineData(FileAttributes.System)]
    [InlineData((FileAttributes)0x40000)]
    [InlineData((FileAttributes)0x400000)]
    public void DoesNotDescendIntoLinksCloudOrSystemChildren(FileAttributes unsafeAttributes)
    {
        var fixture = new Fixture();
        string cache = fixture.Folder(2, "RetiredStudio cache");
        string child = fixture.Child(cache, "linked", unsafeAttributes);

        Assert.Empty(fixture.Scan().Candidates);
        Assert.DoesNotContain(child, fixture.FileSystem.Reads);
    }

    [Fact]
    public void InspectionLimitsDoNotTurnAnUnseenExecutableIntoALeftover()
    {
        var fixture = new Fixture();
        string current = fixture.Folder(2, "RetiredStudio cache");
        for (int i = 0; i < 8; i++) current = fixture.Child(current, "deep");
        fixture.File(current, "still-installed.exe");

        Assert.Empty(fixture.Scan().Candidates);
        Assert.NotEmpty(fixture.Scan().Warnings);
    }

    [Fact]
    public void TooManyEntriesAndEnumerationErrorsDoNotYieldCandidates()
    {
        var fixture = new Fixture();
        string cache = fixture.Folder(2, "RetiredStudio cache");
        fixture.FileSystem.Directories[cache] = new(true, FileAttributes.Directory, fixture.Old,
            Enumerable.Range(0, 4100).Select(i => new LeftoverEntry(i + ".log", 0, fixture.Old)).ToArray());
        Assert.Empty(fixture.Scan().Candidates);
        fixture.FileSystem.Directories[cache] = new(true, FileAttributes.Directory, fixture.Old, [], "Enumeration failed");
        Assert.Empty(fixture.Scan().Candidates);
    }

    [Theory]
    [InlineData("shortcut.lnk")] [InlineData("document.docx")] [InlineData("app.unknown")]
    public void UnresolvedShortcutsAndUnknownFilesProtectRelatedFolders(string name)
    {
        var fixture = new Fixture();
        string menu = fixture.Folder(5, "Codex");
        fixture.File(menu, name);
        fixture.Folder(4, "Codex cache");

        Assert.Empty(fixture.Scan().Candidates);
    }

    [Fact]
    public void DuplicateOrNestedRootIsNotIndependentCorroboration()
    {
        var fixture = new Fixture();
        string folder = fixture.Folder(2, "RetiredStudio");
        var duplicatedRoots = new[] { fixture.Roots[2], fixture.Roots[2] };
        Assert.Empty(fixture.Scanner(duplicatedRoots).Scan().Candidates);

        string nestedRoot = fixture.Child(folder, "Nested");
        fixture.Child(nestedRoot, "RetiredStudio");
        Assert.Empty(fixture.Scanner([fixture.Roots[2], new(nestedRoot, "Nested")]).Scan().Candidates);
    }

    [Fact]
    public void CancellationDuringFolderEnumerationStopsWithoutPublishingPartialSuggestions()
    {
        var fixture = new Fixture();
        fixture.Folder(2, "RetiredStudio cache");
        using var cancellation = new CancellationTokenSource();
        fixture.FileSystem.BeforeRead = _ => cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => fixture.Scanner().Scan(cancellation.Token));
    }

    [Fact]
    public void AlreadyCancelledScanDoesNotReadRegistryOrFolders()
    {
        var fixture = new Fixture();
        Assert.Throws<OperationCanceledException>(() => fixture.Scanner().Scan(new CancellationToken(true)));
        Assert.Empty(fixture.Registry.Reads);
        Assert.Empty(fixture.FileSystem.Reads);
    }

    [Fact]
    public void StorePackageFamilyProtectsCodexWithoutAnUninstallEntryAndWithoutReadingPackageContents()
    {
        var fixture = new Fixture();
        fixture.Folder(0, "Codex cache"); // Discovered before Local AppData's package-family names.
        fixture.Folder(3, "Codex");
        string packages = fixture.Folder(4, "Packages");
        string package = fixture.Child(packages, "OpenAI.Codex_abcdefghijklm");

        Assert.Empty(fixture.Scan().Candidates);
        Assert.DoesNotContain(package, fixture.FileSystem.Reads);
    }

    [Fact]
    public void UnreadableStorePackageNamesWithholdSuggestions()
    {
        var fixture = new Fixture();
        fixture.Folder(2, "RetiredStudio cache");
        string packages = fixture.Folder(4, "Packages");
        fixture.FileSystem.Directories[packages] = new(false, 0, default, [], "Access denied");

        var result = fixture.Scan();
        Assert.False(result.InventoryComplete);
        Assert.Empty(result.Candidates);
    }

    [WindowsFact]
    public void NativeMetadataAdapterDistinguishesMissingFolderFromExistingEmptyFolder()
    {
        using var fixture = new ScanFixture();
        var fileSystem = new WindowsLeftoverFileSystem();
        var missing = fileSystem.ReadDirectory(Path.Combine(fixture.Root, "missing"), default);
        var existing = fileSystem.ReadDirectory(fixture.Root, default);

        Assert.False(missing.Exists);
        Assert.Null(missing.Error);
        Assert.Equal((FileAttributes)0, missing.Attributes);
        Assert.True(existing.Exists);
        Assert.Empty(existing.Entries);
        Assert.Null(existing.Error);
    }

    [JunctionFact]
    public void NativeMetadataAdapterReturnsJunctionWithoutEnumeratingItsTarget()
    {
        using var fixture = new ScanFixture();
        fixture.File(@"target\application.exe", 20);
        string link = fixture.Junction("link", Path.Combine(fixture.Root, "target"));

        var listing = new WindowsLeftoverFileSystem().ReadDirectory(link, default);

        Assert.True(listing.Exists);
        Assert.True((listing.Attributes & FileAttributes.ReparsePoint) != 0);
        Assert.Empty(listing.Entries);
    }

    private sealed class Fixture
    {
        public DateTimeOffset Now { get; } = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        public DateTime Old => Now.AddDays(-180).UtcDateTime;
        public FakeRegistry Registry { get; } = new();
        public FakeFolders FileSystem { get; } = new();
        public LeftoverRoot[] Roots { get; } =
        [
            new(@"C:\Program Files", "Program Files"), new(@"C:\Program Files (x86)", "Program Files (x86)"),
            new(@"C:\ProgramData", "ProgramData"), new(@"C:\Users\Fixture\AppData\Roaming", "Roaming AppData"),
            new(@"C:\Users\Fixture\AppData\Local", "Local AppData", ProtectPackageNames: true),
            new(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs", "Shared Start Menu"),
            new(@"C:\Users\Fixture\AppData\Roaming\Microsoft\Windows\Start Menu\Programs", "User Start Menu"),
            new(@"C:\Users\Fixture\AppData\Local\Programs", "User programs"),
        ];

        public Fixture()
        {
            foreach (var root in Roots) FileSystem.Directories[root.Path] = new(true, FileAttributes.Directory, Old, []);
        }

        public string Folder(int root, string name) => Child(Roots[root].Path, name);
        public string Child(string parent, string name, FileAttributes attributes = 0, DateTime? modified = null)
        {
            string path = Path.Combine(parent, name);
            attributes |= FileAttributes.Directory;
            Add(parent, new(name, attributes, modified ?? Old));
            FileSystem.Directories[path] = new(true, attributes, modified ?? Old, []);
            return path;
        }

        public void File(string parent, string name, DateTime? modified = null) => Add(parent, new(name, 0, modified ?? Old));

        private void Add(string parent, LeftoverEntry entry)
        {
            var directory = FileSystem.Directories[parent];
            FileSystem.Directories[parent] = directory with { Entries = directory.Entries.Append(entry).ToArray() };
        }

        public LeftoverScanner Scanner(IReadOnlyList<LeftoverRoot>? roots = null) => new(Registry, FileSystem, roots ?? Roots, new FixedClock(Now));
        public LeftoverScanResult Scan() => Scanner().Scan();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeRegistry : IUninstallRegistry
    {
        public Dictionary<UninstallLocation, UninstallRead> Values { get; } = [];
        public List<UninstallLocation> Reads { get; } = [];
        public UninstallRead Read(UninstallLocation location, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads.Add(location);
            return Values.GetValueOrDefault(location, new([]));
        }
    }

    private sealed class FakeFolders : ILeftoverFileSystem
    {
        public Dictionary<string, LeftoverDirectory> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Reads { get; } = [];
        public Action<string>? BeforeRead { get; set; }
        public LeftoverDirectory ReadDirectory(string path, CancellationToken cancellationToken)
        {
            BeforeRead?.Invoke(path);
            cancellationToken.ThrowIfCancellationRequested();
            Reads.Add(path);
            return Directories.GetValueOrDefault(path, new(false, 0, default, []));
        }
    }
}
