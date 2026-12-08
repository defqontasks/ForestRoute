using System.Diagnostics;
using System.Text.Json;
using ForestRoute.Core.Health;
using Xunit;
using Xunit.Abstractions;

namespace ForestRoute.Core.Tests;

public sealed class SystemHealthTests(ITestOutputHelper output)
{
    [WindowsFact]
    public async Task MetricsSnapshotHasHonestLocalMeasurementsAndResetsItsBaseline()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sampler = new WindowsMetricsSampler();
        var first = sampler.Capture();
        Assert.Null(first.CpuPercent);
        Assert.Null(first.Network.IncomingBytesPerSecond);
        await Task.Delay(250);
        var snapshot = sampler.Capture();
        Assert.InRange(snapshot.CapturedAt, first.CapturedAt, DateTimeOffset.UtcNow);
        Assert.NotNull(snapshot.Memory);
        Assert.True(snapshot.Memory.TotalBytes > 0);
        Assert.InRange(snapshot.Memory.UsedBytes, 0UL, snapshot.Memory.TotalBytes);
        if (snapshot.CpuPercent is { } cpu) Assert.InRange(cpu, 0, 100);
        foreach (double? rate in new[] { snapshot.Disk.IncomingBytesPerSecond, snapshot.Disk.OutgoingBytesPerSecond,
                     snapshot.Network.IncomingBytesPerSecond, snapshot.Network.OutgoingBytesPerSecond })
            if (rate is { } value) Assert.True(double.IsFinite(value) && value >= 0);
        Assert.All(snapshot.Drives, drive => { if (drive.UsedPercent is { } fill) Assert.InRange(fill, 0, 100); });
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(snapshot));
        foreach (string field in new[] { "CapturedAt", "CpuPercent", "Memory", "Disk", "Network", "Drives" })
            Assert.True(json.RootElement.TryGetProperty(field, out _));
        output.WriteLine(JsonSerializer.Serialize(snapshot));
        sampler.Reset();
        var reset = sampler.Capture();
        Assert.Null(reset.CpuPercent);
        Assert.Null(reset.Disk.IncomingBytesPerSecond);
        Assert.Null(reset.Network.OutgoingBytesPerSecond);
    }

    [Theory]
    [InlineData(1000, 250, 750, 75)]
    [InlineData(1000, 0, 1000, 100)]
    [InlineData(1000, 1000, 0, 0)]
    public void DriveFillUsesUsedSpace(long total, long free, long used, double percent)
    {
        var drive = new DriveSnapshot("Fixture (C:)", "Local volume", total, free);
        Assert.Equal(used, drive.UsedBytes);
        Assert.Equal(percent, drive.UsedPercent);
        Assert.Equal(percent, drive.FillPercent);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(0L, 0L)]
    [InlineData(100L, -1L)]
    [InlineData(100L, 101L)]
    public void MissingOrInvalidCapacityIsNotShownAsMeasuredEmptySpace(long? total, long? free)
    {
        var drive = new DriveSnapshot("Fixture", "Local volume", total, free);
        Assert.False(drive.HasCapacity);
        Assert.Null(drive.UsedBytes);
        Assert.Null(drive.UsedPercent);
        Assert.Equal(0, drive.FillPercent);
        Assert.Equal("Not available", drive.PercentText);
        Assert.Equal("Not available", drive.FreeText);
    }

    [Fact]
    public void StorageUnavailableAndPermissionDeniedRemainExplicitlyUnknown()
    {
        foreach (var result in new[] { StorageHealthReader.Read(() => []),
                     StorageHealthReader.Read(() => throw new UnauthorizedAccessException("fixture")),
                     StorageHealthReader.Read(() => throw new TimeoutException("fixture")) })
        {
            var drive = Assert.Single(result);
            Assert.Equal("Not available", drive.HealthText);
            Assert.Equal("Not available", drive.TemperatureText);
        }
        var unsupported = StorageHealthSnapshot.FromCounters("Virtual disk", null, 0);
        Assert.Null(unsupported.WindowsHealth);
        Assert.Null(unsupported.TemperatureCelsius);
        Assert.Null(StorageHealthSnapshot.FromCounters("Unknown", 5, 255).TemperatureCelsius);
        Assert.Null(StorageHealthSnapshot.FromCounters("Unknown", 5, null).WindowsHealth);
        var real = StorageHealthSnapshot.FromCounters("Device", 1, 42);
        Assert.Equal("Warning (Windows)", real.HealthText);
        Assert.Equal("42 °C", real.TemperatureText);
    }

    [WindowsFact]
    public void RealStorageProviderCanBeUnavailableWithoutFailingThePage()
    {
        if (!OperatingSystem.IsWindows()) return;
        var storage = WindowsStorageHealth.Capture();
        Assert.NotEmpty(storage);
        Assert.All(storage, s => Assert.False(string.IsNullOrWhiteSpace(s.TemperatureText)));
        output.WriteLine(JsonSerializer.Serialize(storage));
    }

    [Fact]
    public void ProcessFiltersAndEverySortDirectionPreserveUnknownCounters()
    {
        ProcessSnapshot[] rows = [new(20, "Beta", 1, 5, 400, "sam"), new(10, "Alpha", 2, null, null, "system"), new(30, "Gamma", 3, 1, 100, "sam")];
        Assert.Equal(new[] { 20, 30, 10 }, ProcessQuery.Apply(rows, "", null, ProcessSort.Cpu, true).Select(p => p.Id));
        Assert.Equal(new[] { 30, 20, 10 }, ProcessQuery.Apply(rows, "", null, ProcessSort.Cpu, false).Select(p => p.Id));
        Assert.Equal(new[] { 20, 30, 10 }, ProcessQuery.Apply(rows, "", null, ProcessSort.Memory, true).Select(p => p.Id));
        Assert.Equal(new[] { 30, 20, 10 }, ProcessQuery.Apply(rows, "", null, ProcessSort.Memory, false).Select(p => p.Id));
        Assert.Equal(new[] { 10, 20, 30 }, ProcessQuery.Apply(rows, "", null, ProcessSort.Name, false).Select(p => p.Id));
        Assert.Equal(new[] { 30, 20, 10 }, ProcessQuery.Apply(rows, "", null, ProcessSort.Name, true).Select(p => p.Id));
        Assert.Equal(new[] { 30, 20, 10 }, ProcessQuery.Apply(rows, "", null, ProcessSort.Pid, true).Select(p => p.Id));
        Assert.Equal(new[] { 10, 20, 30 }, ProcessQuery.Apply(rows, "", null, ProcessSort.Pid, false).Select(p => p.Id));
        Assert.Equal(10, ProcessQuery.Apply(rows, "", null, ProcessSort.User, true)[0].Id);
        Assert.Equal(20, ProcessQuery.Apply(rows, "", null, ProcessSort.User, false)[0].Id);
        Assert.Equal(20, Assert.Single(ProcessQuery.Apply(rows, " beTA ", "sam", ProcessSort.Name, false)).Id);
        Assert.Empty(ProcessQuery.Apply(rows, "Alpha", "sam", ProcessSort.Name, false));
        Assert.Equal("Not available", rows[1].CpuText);
    }

    [Fact]
    public void SparklineHistoryIsBoundedAndPreservesMissingSampleGaps()
    {
        var history = new MetricHistory(3);
        foreach (var n in new double?[] { 5, 6, double.NaN, 8 }) history.Add(n);
        Assert.Equal(new double?[] { 6, null, 8 }, history.Values);
        history.Clear(); Assert.Empty(history.Values);
    }

    [WindowsFact]
    public async Task KnownFixtureAppearsWithMeasuredCpuMemoryAndUser()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = StartFixture();
        try
        {
            var sampler = new WindowsProcesses();
            var first = Assert.Single(sampler.Capture(), p => p.Id == fixture.Id);
            Assert.Equal(fixture.ProcessName, first.Name);
            Assert.Equal(fixture.StartTime.ToUniversalTime().Ticks, first.StartedUtcTicks);
            Assert.Null(first.CpuPercent);
            Assert.Equal(sampler.CurrentUser, first.User);
            await Task.Delay(150);
            var next = Assert.Single(sampler.Capture(), p => p.Id == fixture.Id);
            Assert.NotNull(next.CpuPercent);
            Assert.InRange(next.CpuPercent.Value, 0, 100);
            Assert.True(next.MemoryBytes > 0);
        }
        finally { StopFixture(fixture); }
    }

    [WindowsFact]
    public async Task BasicMissingConfirmationCancelAndStaleIdentityNeverKillFixture()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = StartFixture();
        try
        {
            var target = new WindowsProcesses().Capture().Single(p => p.Id == fixture.Id);
            var actions = new ProcessActions();
            int prompts = 0;
            Task<bool> Cancel(ProcessSnapshot _, ProcessAction __) { prompts++; return Task.FromResult(false); }
            Assert.False((await actions.ExecuteAsync(target, ProcessAction.EndTask, false, Cancel)).Succeeded);
            Assert.Equal(0, prompts);
            await Assert.ThrowsAsync<ArgumentNullException>(() => OperatingSystem.IsWindows()
                ? actions.ExecuteAsync(target, ProcessAction.EndTask, true, null!) : Task.CompletedTask);
            Assert.False((await actions.ExecuteAsync(target, ProcessAction.EndTask, true, Cancel)).Succeeded);
            Assert.Equal(1, prompts);
            Assert.False((await actions.ExecuteAsync(target, ProcessAction.CloseWindow, true, Cancel)).Succeeded);
            Assert.Equal(2, prompts);
            Assert.False((await actions.ExecuteAsync(target with { StartedUtcTicks = target.StartedUtcTicks + 1 }, ProcessAction.EndTask, true, Cancel)).Succeeded);
            Assert.Equal(2, prompts);
            Assert.False(fixture.HasExited);
            var self = new WindowsProcesses().Capture().Single(p => p.Id == Environment.ProcessId);
            Assert.False((await actions.ExecuteAsync(self, ProcessAction.EndTask, true, Cancel)).Succeeded);
            Assert.Equal(2, prompts);
        }
        finally { StopFixture(fixture); }
    }

    [WindowsFact]
    public async Task ConfirmedEndTaskEndsOnlyTheShortLivedFixture()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = StartFixture();
        try
        {
            var target = new WindowsProcesses().Capture().Single(p => p.Id == fixture.Id);
            int prompts = 0;
            var result = await new ProcessActions().ExecuteAsync(target, ProcessAction.EndTask, true, (p, action) =>
            {
                Assert.Equal(fixture.Id, p.Id);
                Assert.Equal(ProcessAction.EndTask, action);
                Assert.False(fixture.HasExited);
                prompts++;
                return Task.FromResult(true);
            });
            Assert.True(result.Succeeded, result.Message);
            Assert.Equal(1, prompts);
            await fixture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(fixture.HasExited);
        }
        finally { StopFixture(fixture); }
    }

    private static Process StartFixture() => Process.Start(new ProcessStartInfo
    {
        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
        Arguments = "-NoLogo -NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 20\"",
        UseShellExecute = false, CreateNoWindow = true
    }) ?? throw new InvalidOperationException("Could not start short-lived health fixture.");

    private static void StopFixture(Process process)
    {
        if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
    }
}
