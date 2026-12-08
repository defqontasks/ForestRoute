using ForestRoute.Core.Temperatures;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class TemperatureTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static SensorReading Reading(double? value = 50, HardwareKind hardware = HardwareKind.Cpu,
        SensorKind kind = SensorKind.Temperature, string id = "cpu/package") => new(id, hardware.ToString(), hardware,
            "Package", kind, value, kind == SensorKind.Temperature ? "°C" : kind == SensorKind.Fan ? "RPM" : "V");
    private static SourceSnapshot Source(string name, params SensorReading[] readings) => new(name, readings, SensorAvailability.Available, "Fixture");
    private static TemperatureService Service(params ITemperatureSource[] sources) => new(sources, () => Task.FromResult(new TemperatureEnvironment(false, true, true)));

    [Theory]
    [InlineData(HardwareKind.Cpu, 69.99, TemperatureStatus.Normal)]
    [InlineData(HardwareKind.Cpu, 70, TemperatureStatus.Warm)]
    [InlineData(HardwareKind.Cpu, 84.99, TemperatureStatus.Warm)]
    [InlineData(HardwareKind.Cpu, 85, TemperatureStatus.Hot)]
    [InlineData(HardwareKind.Gpu, 74.99, TemperatureStatus.Normal)]
    [InlineData(HardwareKind.Gpu, 75, TemperatureStatus.Warm)]
    [InlineData(HardwareKind.Gpu, 87.99, TemperatureStatus.Warm)]
    [InlineData(HardwareKind.Gpu, 88, TemperatureStatus.Hot)]
    [InlineData(HardwareKind.Storage, 49.99, TemperatureStatus.Normal)]
    [InlineData(HardwareKind.Storage, 50, TemperatureStatus.Warm)]
    [InlineData(HardwareKind.Storage, 64.99, TemperatureStatus.Warm)]
    [InlineData(HardwareKind.Storage, 65, TemperatureStatus.Hot)]
    [InlineData(HardwareKind.Board, 59.99, TemperatureStatus.Normal)]
    [InlineData(HardwareKind.Board, 60, TemperatureStatus.Warm)]
    [InlineData(HardwareKind.Board, 74.99, TemperatureStatus.Warm)]
    [InlineData(HardwareKind.Board, 75, TemperatureStatus.Hot)]
    public void ThresholdBoundaries(HardwareKind kind, double value, TemperatureStatus expected) =>
        Assert.Equal(expected, TemperatureStatusClassifier.Classify(kind, value));

    [Theory]
    [InlineData(null, false)] [InlineData(double.NaN, false)] [InlineData(double.PositiveInfinity, false)]
    [InlineData(double.NegativeInfinity, false)] [InlineData(-1d, false)] [InlineData(0d, false)]
    [InlineData(125.01, false)] [InlineData(255d, false)] [InlineData(0.1, true)] [InlineData(125d, true)]
    public void ValidatesTemperature(double? value, bool expected) => Assert.Equal(expected, SensorValidation.IsValid(Reading(value)));

    [Fact]
    public void DistanceToThermalLimitIsNotAnAbsoluteTemperature() =>
        Assert.False(SensorValidation.IsValid(Reading(80) with { SensorName = "CPU Core #1 Distance to TjMax" }));

    [Theory]
    [InlineData(SensorKind.Fan, 0, true)] [InlineData(SensorKind.Fan, -1, false)] [InlineData(SensorKind.Fan, 1400, true)]
    [InlineData(SensorKind.Voltage, -12, true)] [InlineData(SensorKind.Voltage, 0, true)]
    [InlineData(SensorKind.Voltage, double.NaN, false)]
    public void AncillaryValidation(SensorKind kind, double value, bool expected) => Assert.Equal(expected, SensorValidation.IsValid(Reading(value, kind: kind)));

    [Theory]
    [InlineData(SensorKind.Fan, 1400)] [InlineData(SensorKind.Voltage, 12)]
    public void FansAndVoltagesNeverHaveTemperatureStatus(SensorKind kind, double value)
    {
        var sensor = Assert.Single(new SensorTracker().Sample([Reading(value, kind: kind)], Start));
        Assert.Null(sensor.Status); Assert.Equal(value, sensor.Current);
    }

    [Fact]
    public void TrackerKeepsCurrentMinMaxAndCapsHistory()
    {
        var tracker = new SensorTracker(3);
        tracker.Sample([Reading(40)], Start);
        tracker.Sample([Reading(70)], Start.AddSeconds(2));
        tracker.Sample([Reading(30)], Start.AddSeconds(4));
        var last = Assert.Single(tracker.Sample([Reading(50)], Start.AddSeconds(6)));
        Assert.Equal(50, last.Current); Assert.Equal(30, last.Min); Assert.Equal(70, last.Max);
        Assert.Equal(new double?[] { 70, 30, 50 }, last.History.Select(p => p.Value));
    }

    [Fact]
    public void MissingInvalidReadingsAreGapsNotStaleCurrentOrZeroMin()
    {
        var tracker = new SensorTracker();
        tracker.Sample([Reading(50)], Start);
        var missing = Assert.Single(tracker.Sample([Reading(0)], Start.AddSeconds(2)));
        Assert.Null(missing.Current); Assert.Null(missing.Status); Assert.Equal(50, missing.Min); Assert.Null(missing.History[^1].Value);
        var returned = Assert.Single(tracker.Sample([Reading(60)], Start.AddMinutes(4)));
        Assert.Equal(50, returned.Min); Assert.Equal(60, returned.Max); Assert.Single(returned.History);
    }

    [Fact]
    public void TrackerSeparatesPhysicalSensorsWithSameName()
    {
        var tracker = new SensorTracker();
        var sensors = tracker.Sample([Reading(45, id: "drive/0"), Reading(55, id: "drive/1")], Start);
        Assert.Equal(2, sensors.Count); Assert.Equal(45, sensors[0].Min); Assert.Equal(55, sensors[1].Min);
    }

    [Fact]
    public void MergePrefersLhmRegardlessOfSourceOrderAndFallsBackPerKind()
    {
        var result = TemperatureMerger.Merge([
            Source("Windows storage reliability", Reading(35, HardwareKind.Storage, id: "drive")),
            Source("Windows thermal zones", Reading(40, HardwareKind.Board, id: "zone"), Reading(65, id: "fallback-cpu")),
            Source("LibreHardwareMonitor", Reading(55))]);
        Assert.Equal(new[] { "cpu/package", "drive", "zone" }, result.Select(r => r.Id));
    }

    [Fact]
    public void InvalidLhmTemperatureDoesNotSuppressFallbackAndFanDoesNotSuppressThermalZone()
    {
        var result = TemperatureMerger.Merge([
            Source("LibreHardwareMonitor", Reading(0, HardwareKind.Storage, id: "bad"), Reading(800, HardwareKind.Board, SensorKind.Fan, "fan")),
            Source("Windows storage reliability", Reading(45, HardwareKind.Storage, id: "drive")),
            Source("Windows thermal zones", Reading(41, HardwareKind.Board, id: "zone"))]);
        Assert.Equal(3, result.Count); Assert.DoesNotContain(result, r => r.Id == "bad");
    }

    [Fact]
    public void DedupeUsesStableIdentityAndPreservesDistinctCoresAndDrives()
    {
        var result = TemperatureMerger.Merge([Source("LibreHardwareMonitor", Reading(id: "core/0"), Reading(id: "CORE/0"),
            Reading(id: "core/1"), Reading(hardware: HardwareKind.Storage, id: "drive/0"), Reading(hardware: HardwareKind.Storage, id: "drive/1")),
            Source("Windows storage reliability", Reading(hardware: HardwareKind.Storage, id: "other-drive-reading"))]);
        Assert.Equal(4, result.Count);
    }

    [Fact]
    public async Task VirtualMachineNeverCallsHardwareAndHasNoFakeValues()
    {
        var fake = new Fake("LibreHardwareMonitor", () => throw new InvalidOperationException("Must not be called"));
        await using var service = new TemperatureService([fake], () => Task.FromResult(new TemperatureEnvironment(true, false, false)));
        service.SetActive(true); var result = (await service.SampleAsync())!;
        Assert.Equal(0, fake.Calls); Assert.Empty(result.Sensors); Assert.Equal(TemperatureMessages.VirtualMachine, result.Message);
        Assert.All(result.Groups, g => { Assert.Null(g.Hottest); Assert.Equal(SensorAvailability.VirtualMachine, g.Availability); });
        Assert.All(result.Sources, s => Assert.Equal(SensorAvailability.VirtualMachine, s.Availability));
        Assert.False(result.NeedsAdministrator); Assert.False(result.NeedsPawnIo);
    }

    [Theory]
    [InlineData(true, "Virtual Machine", "Microsoft Corporation", true)]
    [InlineData(false, "VMware Virtual Platform", "VMware, Inc.", true)]
    [InlineData(false, "VirtualBox", "innotek GmbH", true)]
    [InlineData(true, "XPS 15", "Dell Inc.", false)]
    [InlineData(false, "ThinkPad", "Lenovo", false)]
    public void VmDetectionDistinguishesHyperVHostFromGuest(bool hypervisor, string model, string vendor, bool expected) =>
        Assert.Equal(expected, VirtualMachineDetection.IsVirtualMachine(hypervisor, model, vendor));

    [Fact]
    public async Task ThrowingSourceBecomesErrorWhileOtherSourcesRemainAvailable()
    {
        await using var service = Service(new Fake("LibreHardwareMonitor", () => throw new IOException("Device disappeared")),
            new Fake("Windows thermal zones", () => Task.FromResult(Source("Windows thermal zones", Reading(40, HardwareKind.Board)))));
        service.SetActive(true); var result = (await service.SampleAsync())!;
        Assert.Equal(SensorAvailability.Error, result.Sources[0].Availability);
        Assert.Equal("Device disappeared", result.Sources[0].Reason);
        Assert.Single(result.Sensors); Assert.Equal(40, result.Groups[3].Hottest!.Current);
    }

    [Fact]
    public async Task NoSensorsGivesReasonsForEveryUnavailableGroup()
    {
        await using var service = Service(new Fake("LibreHardwareMonitor", () => Task.FromResult(Source("LibreHardwareMonitor", Reading(null)))));
        service.SetActive(true); var result = (await service.SampleAsync())!;
        Assert.Empty(result.Sensors); Assert.Equal(4, result.Groups.Count);
        Assert.All(result.Groups, g => { Assert.Null(g.Hottest); Assert.Equal(SensorAvailability.NotPresent, g.Availability); Assert.NotEmpty(g.Reason); });
        Assert.Equal(SensorAvailability.NotPresent, result.Sources[0].Availability);
    }

    [Theory]
    [InlineData(false, false, true, true)] [InlineData(true, false, false, true)]
    [InlineData(false, true, true, false)] [InlineData(true, true, false, false)]
    public void AdminAndPawnIoMessageSelection(bool elevated, bool pawn, bool needsAdmin, bool needsPawn)
    {
        var snapshot = TemperatureMessages.Create(Start, [], [], new(false, elevated, pawn));
        Assert.Equal(needsAdmin, snapshot.NeedsAdministrator); Assert.Equal(needsPawn, snapshot.NeedsPawnIo);
        if (needsPawn) Assert.Equal(SensorAvailability.DriverNotInstalled, snapshot.Groups[0].Availability);
    }

    [Fact]
    public void AvailableGroupsSuppressUnneededAdminAndDriverAdvice()
    {
        var tracker = new SensorTracker();
        var sensors = tracker.Sample(Enum.GetValues<HardwareKind>().Select(k => Reading(45, k, id: k.ToString())), Start);
        var result = TemperatureMessages.Create(Start, sensors, [], new(false, false, false));
        Assert.False(result.NeedsPawnIo); Assert.False(result.NeedsAdministrator);
    }

    [Fact]
    public void UnknownDriverCheckDoesNotClaimMissingDriver()
    {
        var result = TemperatureMessages.Create(Start, [], [], new(false, false, null));
        Assert.False(result.NeedsPawnIo);
    }

    [Fact]
    public void ArmCpuDoesNotSuggestInstallingAnIntelAmdDriver()
    {
        var result = TemperatureMessages.Create(Start, [], [], new(false, true, false, CpuUsesPawnIo: false));
        Assert.False(result.NeedsPawnIo); Assert.Equal(SensorAvailability.NotPresent, result.Groups[0].Availability);
        Assert.Contains("ARM64", result.Groups[0].Reason);
    }

    [Theory]
    [InlineData(300, 26.85)] [InlineData(313.15, 40)] [InlineData(273.15, 0)]
    public void KelvinConversion(double input, double expected) => Assert.Equal(expected, SensorValidation.KelvinToCelsius(input), 8);
    [Theory]
    [InlineData(3000, 26.85)] [InlineData(3132, 40.05)] [InlineData(2731.5, 0)]
    public void DeciKelvinConversion(double input, double expected) => Assert.Equal(expected, SensorValidation.DeciKelvinToCelsius(input), 8);

    [Fact]
    public async Task HiddenPageDoesNotReadAndNavigationPreservesMinMax()
    {
        double temperature = 50;
        var fake = new Fake("LibreHardwareMonitor", () => Task.FromResult(Source("LibreHardwareMonitor", Reading(temperature))));
        await using var service = Service(fake);
        Assert.Null(await service.SampleAsync()); Assert.Equal(0, fake.Calls);
        service.SetActive(true); await service.SampleAsync();
        service.SetActive(false); temperature = 80; await service.SampleAsync(); Assert.Equal(1, fake.Calls);
        service.SetActive(true); var result = (await service.SampleAsync())!;
        var sensor = Assert.Single(result.Sensors); Assert.Equal(50, sensor.Min); Assert.Equal(80, sensor.Max); Assert.Equal(80, sensor.Current);
    }

    [Fact]
    public async Task InFlightSampleIsDiscardedWhenPageLeaves()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<SourceSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new Fake("LibreHardwareMonitor", () => { started.SetResult(); return pending.Task; });
        await using var service = Service(fake); service.SetActive(true);
        var sample = service.SampleAsync(); await started.Task.WaitAsync(TimeSpan.FromSeconds(3)); service.SetActive(false);
        pending.SetResult(Source("LibreHardwareMonitor", Reading(70))); Assert.Null(await sample); Assert.Null(service.Latest);
    }

    [Fact]
    public async Task TimeoutHasBackoffNeverOverlapsAndDisposesAfterOutstandingRead()
    {
        var pending = new TaskCompletionSource<SourceSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new Fake("LibreHardwareMonitor", () => pending.Task);
        var service = new TemperatureService([fake], () => Task.FromResult(new TemperatureEnvironment(false, true, true)),
            TimeSpan.FromMilliseconds(50), TimeSpan.FromMinutes(1));
        service.SetActive(true); var result = (await service.SampleAsync())!;
        Assert.Equal(SensorAvailability.Error, result.Sources[0].Availability); Assert.Contains("timed out", result.Sources[0].Reason);
        await service.SampleAsync(); Assert.Equal(1, fake.Calls);
        var close = service.DisposeAsync().AsTask(); Assert.False(fake.Disposed);
        pending.SetResult(Source("LibreHardwareMonitor", Reading(90))); await close;
        Assert.True(fake.Disposed); Assert.Empty(service.Latest!.Sensors);
    }

    [Fact]
    public async Task FaultedSourceBacksOffAndAccessDeniedIsExplicit()
    {
        var fake = new Fake("Windows thermal zones", () => throw new UnauthorizedAccessException("Access denied"));
        await using var service = Service(fake); service.SetActive(true);
        var result = (await service.SampleAsync())!; await service.SampleAsync();
        Assert.Equal(1, fake.Calls); Assert.Equal(SensorAvailability.NeedsAdministrator, result.Sources[0].Availability);
        Assert.Equal(SensorAvailability.NeedsAdministrator, result.Groups[3].Availability);
    }

    private sealed class Fake(string name, Func<Task<SourceSnapshot>> read) : ITemperatureSource, IDisposable
    {
        public string Name => name;
        public int Calls { get; private set; }
        public bool Disposed { get; private set; }
        public Task<SourceSnapshot> ReadAsync() { Calls++; return read(); }
        public void Dispose() => Disposed = true;
    }
}
