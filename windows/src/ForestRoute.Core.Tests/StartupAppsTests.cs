using System.Text.Json;
using System.Xml;
using ForestRoute.Core.Startup;
using Microsoft.Win32;
using Xunit;
using Xunit.Abstractions;

namespace ForestRoute.Core.Tests;

public sealed class StartupAppsTests(ITestOutputHelper output)
{
    private static readonly RegistryAddress Address = new(false, false, @"Software\Fixture\Uninstall\App");
    private static readonly InstalledApp App = new(Address, "Fixture", 1024, @"C:\Fixture", "Example", "1", @"""C:\Fixture\uninstall.exe"" /remove", false);
    private static StartupItem Item(StartupKind kind = StartupKind.Run, bool? enabled = true, bool admin = false) =>
        new("fixture", "Fixture", kind, "User Run", "fixture command", enabled, admin, "fingerprint");

    [Fact]
    public void UninstallFixturesExcludeComponentsAndKeepMissingDataHonest()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Startup", "uninstall.json")));
        var entries = json.RootElement.EnumerateArray().Select((row, i) => new UninstallEntry(Address with { Key = Address.Key + i },
            row.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? (object?)p.Value.GetString() : p.Value.GetInt64())));
        var apps = InstalledApps.Parse(entries);
        Assert.Equal(4, apps.Count);
        Assert.Equal(2L * 1024 * 1024 * 1024, apps[0].SizeBytes);
        Assert.EndsWith("/remove", apps[0].OfficialCommand); Assert.False(apps[0].Quiet);
        Assert.EndsWith("/silent", apps[1].OfficialCommand); Assert.True(apps[1].Quiet);
        Assert.Null(apps[2].SizeBytes); Assert.Equal("Not available", apps[2].PathText);
        Assert.Equal("Not available", apps[2].LastUsedText); // InstallDate is never substituted for last used.
        Assert.Empty(apps[3].OfficialCommand); Assert.Null(apps[3].SizeBytes);
        Assert.Equal(new[] { "Large App", "Small App", "Protected App", "Unknown App" }, InstalledApps.Query(apps, "", AppSort.SizeDescending).Select(a => a.Name));
        Assert.Equal("Small App", InstalledApps.Query(apps, "", AppSort.SizeAscending)[0].Name);
        Assert.Equal("Large App", Assert.Single(InstalledApps.Query(apps, "  EXAMPLE ", AppSort.Name)).Name);
        Assert.Equal("Small App", Assert.Single(InstalledApps.Query(apps, @"C:\Small", AppSort.Publisher)).Name);
    }

    [Fact]
    public void RunFixturesPreserveScopeViewTypeAndUnknownValues()
    {
        var rows = StartupSources.ParseRun([
            new(Address with { ValueName = "User" }, @"""%LOCALAPPDATA%\Fixture.exe"" /start", 2, false),
            new(Address with { Machine = true, View32 = true, ValueName = "Machine" }, @"C:\Fixture.exe", 1, true),
            new(Address with { ValueName = "Invalid" }, "", 4, false)]);
        Assert.Equal(3, rows.Count);
        Assert.True(rows[0].Enabled); Assert.Contains("%LOCALAPPDATA%", rows[0].Command); Assert.StartsWith("2\n", rows[0].Fingerprint);
        Assert.False(rows[1].Enabled); Assert.True(rows[1].RequiresAdmin); Assert.Contains("32-bit", rows[1].Location);
        Assert.Null(rows[2].Enabled); Assert.Equal("Unknown", rows[2].StatusText);
        Assert.Equal("Registered", rows[0].StatusText);
    }

    [Fact]
    public void StartupFolderFixturesPreserveDisabledAndUnavailableSources()
    {
        var rows = StartupSources.ParseFiles([
            new(@"C:\Fixture\Startup\One.lnk", false, false, 123, 456),
            new(@"C:\Fixture\Startup\.ForestRoute-disabled\Two.lnk", true, true, 789, 123),
            new(@"C:\Fixture\Startup\Cloud.lnk", false, false, 0, 0, false)]);
        Assert.True(rows[0].Enabled); Assert.Equal("123|456", rows[0].Fingerprint);
        Assert.False(rows[1].Enabled); Assert.True(rows[1].RequiresAdmin);
        Assert.Null(rows[2].Enabled); Assert.Equal("Unavailable", rows[2].ActionText);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)] [InlineData(null)]
    public void TaskFixtureIncludesOnlyLogonOrBootTasksAndRetainsUnknownState(bool? enabled)
    {
        string xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Startup", "logon-task.xml"));
        var row = ScheduledTaskParser.Parse(@"\Fixture\Agent", "Agent", xml, enabled);
        Assert.NotNull(row); Assert.Equal(enabled, row.Enabled); Assert.Equal(xml, row.Fingerprint);
        Assert.Contains("startup + logon", row.Location); Assert.Contains("--logon", row.Command);
        Assert.Null(ScheduledTaskParser.Parse("test", "test", xml.Replace("LogonTrigger", "TimeTrigger").Replace("BootTrigger", "CalendarTrigger"), true));
        Assert.Throws<XmlException>(() => ScheduledTaskParser.Parse("x", "x", "<!DOCTYPE Task SYSTEM 'https://example.invalid/test'><Task/>", true));
    }

    [WindowsFact]
    public void OfficialCommandParserPreservesArgumentsWithoutShellWrapping()
    {
        var command = UninstallCommand.Parse(App.OfficialCommand)!;
        Assert.Equal(@"C:\Fixture\uninstall.exe", command.Executable); Assert.Equal("/remove", command.Arguments);
        var msi = UninstallCommand.Parse("MsiExec.exe /I{00000000-0000-0000-0000-000000000001}")!;
        Assert.EndsWith("msiexec.exe", msi.Executable, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/I{00000000-0000-0000-0000-000000000001}", msi.Arguments); // Never rewrite /I into /X.
    }

    [Theory]
    [InlineData("")] [InlineData("https://example.invalid/remove")]
    [InlineData("\\\\server\\share\\remove.exe /u")] [InlineData("C:\\Program Files\\App\\remove.exe /u")]
    [InlineData("relative.exe /u")] [InlineData("\"C:\\App\\remove.exe /u")]
    [InlineData("\"C:\\App\\remove.exe\"extra")]
    public void UnsafeOrAmbiguousCommandsAreNeverGuessed(string value) => Assert.Null(UninstallCommand.Parse(value));

    [WindowsFact]
    public async Task UninstallRequiresConfirmationAndLaunchesOnlyTheSuppliedOfficialCommand()
    {
        var backend = new FakeBackend { Current = App };
        var actions = new StartupActions(backend);
        await Assert.ThrowsAsync<ArgumentNullException>(() => actions.UninstallAsync(App, null!));
        Assert.False((await actions.UninstallAsync(App, _ => Task.FromResult(false))).Succeeded);
        Assert.Empty(backend.Launched); Assert.Equal(0, backend.Reads);
        var result = await actions.UninstallAsync(App, target =>
        {
            Assert.Same(App, target); Assert.Empty(backend.Launched); return Task.FromResult(true);
        });
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(UninstallCommand.Parse(App.OfficialCommand), Assert.Single(backend.Launched));
        Assert.Empty(backend.Changes);
    }

    [Fact]
    public async Task MissingUninstallerIsAMessageAndNoOp()
    {
        var backend = new FakeBackend();
        var result = await new StartupActions(backend).UninstallAsync(App with { OfficialCommand = "" }, _ => throw new Exception("Must not prompt"));
        Assert.False(result.Succeeded); Assert.Contains("No official uninstaller", result.Message);
        Assert.Empty(backend.Launched); Assert.Empty(backend.Changes); Assert.Equal(0, backend.Reads);
    }

    [WindowsFact]
    public async Task OfficialLaunchIntegrationUsesOnlyAnIsolatedSuppliedCommandAfterConfirm()
    {
        if (!OperatingSystem.IsWindows()) return;
        string folder = Path.Combine(Path.GetTempPath(), "ForestRouteStartupTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string marker = Path.Combine(folder, "official-command-ran.txt");
        string preserved = Path.Combine(folder, "app-data.txt"); File.WriteAllText(preserved, "keep");
        string registryRoot = @"Software\ForestRoute\StartupTests\" + Guid.NewGuid().ToString("N");
        var address = new RegistryAddress(false, !Environment.Is64BitOperatingSystem, registryRoot);
        using var hive = WindowsAppRegistry.OpenHive(address);
        try
        {
            string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
            string command = $"\"{executable}\" -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -Command \"[IO.File]::WriteAllText('{marker.Replace("'", "''")}', 'fixture')\"";
            using (var key = hive.CreateSubKey(registryRoot)) { key.SetValue("DisplayName", "Official command test fixture"); key.SetValue("UninstallString", command); }
            var app = new WindowsAppRegistry().ReadApp(address)!;
            var actions = new StartupActions(new WindowsStartupBackend());
            Assert.False((await actions.UninstallAsync(app, _ => Task.FromResult(false))).Succeeded);
            Assert.False(File.Exists(marker));
            Assert.True((await actions.UninstallAsync(app, target =>
            {
                Assert.Equal(command, target.OfficialCommand); Assert.False(File.Exists(marker)); return Task.FromResult(true);
            })).Succeeded);
            for (int i = 0; i < 100 && !File.Exists(marker); i++) await Task.Delay(50);
            Assert.True(File.Exists(marker)); Assert.Equal("keep", File.ReadAllText(preserved));
        }
        finally { hive.DeleteSubKeyTree(registryRoot, false); Directory.Delete(folder, true); }
    }

    [WindowsFact]
    public async Task ChangedUninstallRegistrationAndLaunchFailureCannotReportSuccess()
    {
        var backend = new FakeBackend { Current = App with { OfficialCommand = @"C:\Other.exe" } };
        var result = await new StartupActions(backend).UninstallAsync(App, _ => Task.FromResult(true));
        Assert.False(result.Succeeded); Assert.Contains("changed", result.Message); Assert.Empty(backend.Launched);
        backend.Current = App; backend.Error = new FileNotFoundException("Fixture uninstaller absent");
        result = await new StartupActions(backend).UninstallAsync(App, _ => Task.FromResult(true));
        Assert.False(result.Succeeded); Assert.Contains("absent", result.Message);
    }

    [Theory]
    [InlineData(StartupKind.Run)] [InlineData(StartupKind.StartupFolder)]
    [InlineData(StartupKind.ScheduledTask)] [InlineData(StartupKind.Service)]
    public async Task EveryEnableAndDisableRequiresConfirmation(StartupKind kind)
    {
        var backend = new FakeBackend(); var actions = new StartupActions(backend);
        foreach (bool next in new[] { true, false })
        {
            var item = Item(kind, !next);
            Assert.False((await actions.SetEnabledAsync(item, next, false, true, (_, _) => throw new Exception("Basic must not prompt"))).Succeeded);
            await Assert.ThrowsAsync<ArgumentNullException>(() => actions.SetEnabledAsync(item, next, true, true, null!));
            Assert.False((await actions.SetEnabledAsync(item, next, true, true, (_, _) => Task.FromResult(false))).Succeeded);
            int before = backend.Changes.Count;
            Assert.True((await actions.SetEnabledAsync(item, next, true, true, (target, enabled) =>
            {
                Assert.Same(item, target); Assert.Equal(next, enabled); Assert.Equal(before, backend.Changes.Count); return Task.FromResult(true);
            })).Succeeded);
            Assert.Equal((item, next), backend.Changes.Last());
        }
        Assert.Equal(2, backend.Changes.Count); Assert.Empty(backend.Launched);
    }

    [Fact]
    public async Task UnknownUnchangedAndAdminOnlyItemsCannotChangeSilently()
    {
        var backend = new FakeBackend(); var actions = new StartupActions(backend);
        Task<bool> Unexpected(StartupItem _, bool __) => throw new Exception("No confirmation or write expected");
        Assert.False((await actions.SetEnabledAsync(Item(enabled: null), true, true, true, Unexpected)).Succeeded);
        Assert.False((await actions.SetEnabledAsync(Item(), true, true, true, Unexpected)).Succeeded);
        var result = await actions.SetEnabledAsync(Item(admin: true), false, true, false, Unexpected);
        Assert.True(result.NeedsAdministrator); Assert.Contains("Restart as administrator", result.Message);
        backend.Error = new UnauthorizedAccessException("fixture denied");
        result = await actions.SetEnabledAsync(Item(StartupKind.ScheduledTask), false, true, false, (_, _) => Task.FromResult(true));
        Assert.True(result.NeedsAdministrator); Assert.False(result.Succeeded); Assert.Empty(backend.Changes);
    }

    [Fact]
    public async Task OverlappingRequestsCannotBypassAnOpenConfirmation()
    {
        var backend = new FakeBackend(); var actions = new StartupActions(backend);
        var decision = new TaskCompletionSource<bool>();
        var pending = actions.SetEnabledAsync(Item(), false, true, true, (_, _) => decision.Task);
        var second = await actions.SetEnabledAsync(Item(), false, true, true, (_, _) => Task.FromResult(true));
        Assert.False(second.Succeeded); Assert.Empty(backend.Changes);
        decision.SetResult(false); Assert.False((await pending).Succeeded);
    }

    [WindowsFact]
    public void RunMoveFixturePreservesValueKindAndRefusesConflictsAndStaleCommands()
    {
        if (!OperatingSystem.IsWindows()) return;
        string root = @"Software\ForestRoute\StartupTests\" + Guid.NewGuid().ToString("N");
        var address = new RegistryAddress(false, !Environment.Is64BitOperatingSystem, root + @"\Run", "Fixture");
        using var hive = WindowsAppRegistry.OpenHive(address);
        try
        {
            using (var key = hive.CreateSubKey(address.Key)) key.SetValue("Fixture", @"%TEMP%\fixture.exe --start", RegistryValueKind.ExpandString);
            var row = Assert.Single(StartupSources.ParseRun([new(address, @"%TEMP%\fixture.exe --start", 2, false)]));
            Assert.True(WindowsStartupSources.ChangeRun(row, false, address.Key).Succeeded);
            using (var source = hive.OpenSubKey(address.Key)) Assert.Null(source!.GetValue("Fixture"));
            var savedAddress = address with { Key = address.Key + @"\ForestRouteDisabled" };
            using (var saved = hive.OpenSubKey(savedAddress.Key))
            {
                Assert.Equal(RegistryValueKind.ExpandString, saved!.GetValueKind("Fixture"));
                Assert.Equal(@"%TEMP%\fixture.exe --start", saved.GetValue("Fixture", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
            }
            var savedRow = Assert.Single(StartupSources.ParseRun([new(savedAddress, row.Command, 2, true)]));
            using (var source = hive.OpenSubKey(address.Key, true)) source!.SetValue("Fixture", "conflict");
            Assert.False(WindowsStartupSources.ChangeRun(savedRow, true, address.Key).Succeeded);
            using (var source = hive.OpenSubKey(address.Key, true)) { Assert.Equal("conflict", source!.GetValue("Fixture")); source.DeleteValue("Fixture"); }
            Assert.True(WindowsStartupSources.ChangeRun(savedRow, true, address.Key).Succeeded);
            Assert.False(WindowsStartupSources.ChangeRun(row with { Fingerprint = "changed" }, false, address.Key).Succeeded);
        }
        finally { hive.DeleteSubKeyTree(root, false); }
    }

    [WindowsFact]
    public void StartupFolderRoundTripPreservesBytesAndRefusesStaleFilesAndOverwrites()
    {
        if (!OperatingSystem.IsWindows()) return;
        string root = Path.Combine(Path.GetTempPath(), "ForestRouteStartupTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "Fixture.lnk");
            Assert.Empty(WindowsStartupSources.ReadFolder(Path.Combine(root, ".ForestRoute-disabled"), false, true));
            File.WriteAllBytes(file, [1, 2, 3, 4]); File.WriteAllText(Path.Combine(root, "desktop.ini"), "ignored");
            var row = Assert.Single(WindowsStartupSources.ReadFolder(root, false, false));
            Assert.False(WindowsStartupSources.ChangeFile(row with { Fingerprint = "stale" }, false, root).Succeeded);
            Assert.True(WindowsStartupSources.ChangeFile(row, false, root).Succeeded); Assert.False(File.Exists(file));
            var saved = Assert.Single(WindowsStartupSources.ReadFolder(Path.Combine(root, ".ForestRoute-disabled"), false, true));
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(saved.FilePath!));
            File.WriteAllText(file, "conflict");
            Assert.Throws<IOException>(() => OperatingSystem.IsWindows() ? WindowsStartupSources.ChangeFile(saved, true, root) : null); Assert.Equal("conflict", File.ReadAllText(file));
            File.Delete(file); Assert.True(WindowsStartupSources.ChangeFile(saved, true, root).Succeeded);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(file));
            Assert.False(WindowsStartupSources.ChangeFile(row with { FilePath = Path.Combine(Path.GetTempPath(), "outside.lnk") }, false, root).Succeeded);
        }
        finally { Directory.Delete(root, true); }
    }

    [WindowsFact]
    public void RealProvidersAreReadOnlyAndReportPartialResultsHonestly()
    {
        if (!OperatingSystem.IsWindows()) return;
        var apps = new WindowsAppRegistry().Read();
        var startup = new WindowsStartupSources().Read();
        var tasks = new WindowsTasksAndServices().ReadTasks();
        var services = new WindowsTasksAndServices().ReadServices();
        Assert.All(apps.Items, a => { Assert.NotEmpty(a.Name); Assert.True(a.SizeBytes is null or > 0); Assert.Equal("Not available", a.LastUsedText); });
        Assert.All(tasks.Items, t => Assert.Equal(StartupKind.ScheduledTask, t.Kind));
        Assert.All(services.Items, s => Assert.Equal(StartupKind.Service, s.Kind));
        output.WriteLine($"Read only: apps={apps.Items.Count}, Run/Startup={startup.Items.Count}, tasks={tasks.Items.Count}, services={services.Items.Count}. Read issues={apps.Issues.Count}/{startup.Issues.Count}/{tasks.Issues.Count}/{services.Issues.Count}");
        foreach (string issue in apps.Issues.Concat(startup.Issues).Concat(tasks.Issues).Concat(services.Issues)) output.WriteLine(issue);
    }

    private sealed class FakeBackend : IStartupActionsBackend
    {
        public InstalledApp? Current { get; set; }
        public Exception? Error { get; set; }
        public int Reads { get; private set; }
        public List<OfficialCommand> Launched { get; } = [];
        public List<(StartupItem, bool)> Changes { get; } = [];
        public InstalledApp? ReadApp(RegistryAddress address) { Reads++; Assert.Equal(Address, address); return Current; }
        public void StartOfficialCommand(OfficialCommand command) { if (Error is { } error) throw error; Launched.Add(command); }
        public StartupActionResult SetEnabled(StartupItem item, bool enabled) { if (Error is { } error) throw error; Changes.Add((item, enabled)); return new(true, "Fixture changed"); }
    }
}
