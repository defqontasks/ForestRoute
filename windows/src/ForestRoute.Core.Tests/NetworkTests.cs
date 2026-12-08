using ForestRoute.Core.Network;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class NetworkTests
{
    private const string AdapterId = "{12345678-1234-4321-1234-123456789abc}";
    private static readonly NetworkValue AutomaticDns = new(Dns: DnsConfiguration.Parse(""));
    private static readonly NetworkValue ManualDns = new(Dns: DnsConfiguration.Parse("192.0.2.53, 2001:db8::53"));
    private static Task<bool> Yes(NetworkConfirmation _) => Task.FromResult(true);
    private static Task<bool> No(NetworkConfirmation _) => Task.FromResult(false);

    [Fact]
    public void FixtureParsesAndDisplaysRealAddressesWithoutInventingMissingValues()
    {
        var fixture = NetworkSnapshot.ParseFixture(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Network", "adapters.json")));
        Assert.Equal("Wi-Fi · Up", fixture.Adapters[0].DisplayName);
        Assert.Equal("192.168.1.1\n2001:db8::53", fixture.Adapters[0].DnsText);
        Assert.Equal("IPv4: automatic (network DNS); IPv6: 2001:db8::53", fixture.Adapters[0].Dns!.Description);
        Assert.Equal("2001:db8::53", fixture.Adapters[0].Dns!.EditText);
        Assert.StartsWith("Not available", fixture.Adapters[1].DnsText);
        Assert.Null(fixture.Adapters[1].Dns); Assert.Null(fixture.Adapters[1].Power);
    }
    [Theory]
    [InlineData("1.1.1")][InlineData("2130706433")][InlineData("0x08080808")][InlineData("1.2.3.999")]
    [InlineData("example.com")][InlineData("1.2.3.4,")][InlineData("1.2.3.4,,8.8.8.8")]
    [InlineData("1.2.3.4; whoami")][InlineData("[2001:db8::53]")][InlineData("0.0.0.0")]
    [InlineData("::")][InlineData("ff02::1")][InlineData("224.0.0.1")][InlineData("1.2.3.4,1.2.3.4")]
    public void InvalidDnsIsRejected(string input) => Assert.Throws<ArgumentException>(() => DnsConfiguration.Parse(input));

    [Fact]
    public async Task InvalidTypedDnsNeverConfirmsOrCallsBackend()
    {
        var backend = new FakeBackend { Current = AutomaticDns }; var store = new MemoryUndo(); var actions = new NetworkActions(backend, store);
        int confirmations = 0;
        var bad = new NetworkValue(Dns: new(new(false, ["not an address"]), new(true, [])));
        var result = await actions.ApplyAsync(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, bad, true, c => { confirmations++; return Yes(c); });
        Assert.False(result.Succeeded); Assert.Equal(0, confirmations); Assert.Empty(backend.Events); Assert.Null(store.Value);
    }
    [Fact]
    public async Task DnsRequiresConfirmationThenPersistsUndoBeforeWritingAndVerifies()
    {
        var backend = new FakeBackend { Current = AutomaticDns }; var store = new MemoryUndo(); var actions = new NetworkActions(backend, store);
        backend.OnWrite = () => Assert.NotNull(store.Value);
        bool confirmed = false;
        var result = await actions.ApplyAsync(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, ManualDns, true, c =>
        {
            Assert.Equal("Confirm Network Change", c.Title); Assert.Contains("DNS server assignment", c.Message); Assert.Contains("192.0.2.53", c.Message);
            Assert.DoesNotContain("write", backend.Events); Assert.Null(store.Value); confirmed = true; return Yes(c);
        });
        Assert.True(confirmed); Assert.True(result.Succeeded); Assert.True(NetworkValue.Same(ManualDns, backend.Current));
        Assert.True(NetworkValue.Same(AutomaticDns, store.Value!.Before));
        Assert.Equal(new[] { "read", "read", "write", "read" }, backend.Events);
    }
    [Theory]
    [InlineData(NetworkSetting.Proxy, false)][InlineData(NetworkSetting.Proxy, true)]
    [InlineData(NetworkSetting.AdapterPower, false)][InlineData(NetworkSetting.AdapterPower, true)]
    [InlineData(NetworkSetting.NetworkThrottlingIndex, false)][InlineData(NetworkSetting.NetworkThrottlingIndex, true)]
    public async Task EveryOtherSettingUsesTheSameConfirmationAndUndoBoundary(NetworkSetting kind, bool confirmed)
    {
        var (before, after) = Values(kind); var backend = new FakeBackend { Current = before }; var store = new MemoryUndo();
        var result = await new NetworkActions(backend, store).ApplyAsync(kind, AdapterId, "Fixture target", before, after, true, c =>
        {
            Assert.Equal("Confirm Network Change", c.Title); Assert.Contains(NetworkActions.SettingName(kind), c.Message);
            Assert.Contains(before.Describe(kind), c.Message); Assert.Contains(after.Describe(kind), c.Message);
            Assert.DoesNotContain("write", backend.Events); Assert.Null(store.Value); return Task.FromResult(confirmed);
        });
        Assert.Equal(confirmed, result.Succeeded); Assert.True(NetworkValue.Same(confirmed ? after : before, backend.Current));
        if (confirmed) Assert.True(NetworkValue.Same(before, store.Value!.Before));
        else { Assert.Null(store.Value); Assert.DoesNotContain("write", backend.Events); }
    }
    [Fact]
    public async Task FailedRevertKeepsOriginalUndoForRetry()
    {
        var backend = new FakeBackend { Current = ManualDns, FailWrites = 1 };
        var original = new NetworkChange(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, ManualDns);
        var store = new MemoryUndo { Value = original }; var actions = new NetworkActions(backend, store);
        Assert.False((await actions.RevertAsync(true, Yes)).Succeeded); Assert.Same(original, store.Value);
        Assert.True((await actions.RevertAsync(true, Yes)).Succeeded); Assert.Null(store.Value);
    }
    [Fact]
    public async Task CancelSetLeavesSettingAndExistingUndoUnchanged()
    {
        var previous = new NetworkChange(NetworkSetting.Dns, AdapterId, "Wi-Fi", ManualDns, AutomaticDns);
        var backend = new FakeBackend { Current = AutomaticDns }; var store = new MemoryUndo { Value = previous };
        var result = await new NetworkActions(backend, store).ApplyAsync(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, ManualDns, true, No);
        Assert.False(result.Succeeded); Assert.Same(AutomaticDns, backend.Current); Assert.Same(previous, store.Value);
        Assert.DoesNotContain("write", backend.Events); Assert.Equal(0, store.Saves);
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task FlushRequiresConfirmationAndKeepsUndo(bool confirm)
    {
        var previous = new NetworkChange(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, ManualDns);
        var backend = new FakeBackend(); var store = new MemoryUndo { Value = previous };
        var result = await new NetworkActions(backend, store).FlushAsync(true, c =>
        {
            Assert.Contains("Confirm Network Change", c.Title); Assert.Contains("cannot restore", c.Message); Assert.Empty(backend.Events);
            return Task.FromResult(confirm);
        });
        Assert.Equal(confirm, result.Succeeded); Assert.Equal(confirm ? new[] { "flush" } : [], backend.Events);
        Assert.Same(previous, store.Value); Assert.Equal(0, store.Saves);
    }
    [Theory]
    [InlineData(NetworkSetting.Dns)][InlineData(NetworkSetting.AdapterPower)][InlineData(NetworkSetting.NetworkThrottlingIndex)]
    public async Task MachineSettingsDoNotWriteWithoutAdministratorRights(NetworkSetting kind)
    {
        var (before, after) = Values(kind); var backend = new FakeBackend { Current = before };
        var store = new MemoryUndo(); var actions = new NetworkActions(backend, store);
        var result = await actions.ApplyAsync(kind, AdapterId, "Wi-Fi", before, after, false, Yes);
        Assert.True(result.NeedsAdministrator); Assert.Empty(backend.Events); Assert.Null(store.Value);
        Assert.True((await actions.FlushAsync(false, Yes)).NeedsAdministrator); Assert.Empty(backend.Events);
        store.Value = new(kind, AdapterId, "Wi-Fi", before, after);
        Assert.True((await actions.RevertAsync(false, Yes)).NeedsAdministrator); Assert.Empty(backend.Events);
    }
    [Theory]
    [InlineData(NetworkSetting.Dns)][InlineData(NetworkSetting.Proxy)][InlineData(NetworkSetting.AdapterPower)][InlineData(NetworkSetting.NetworkThrottlingIndex)]
    public async Task RevertConfirmsAndRestoresExactPreviousValues(NetworkSetting kind)
    {
        var (before, after) = Values(kind); var backend = new FakeBackend { Current = after };
        var store = new MemoryUndo { Value = new(kind, AdapterId, "Wi-Fi", before, after) };
        var result = await new NetworkActions(backend, store).RevertAsync(true, c =>
        {
            Assert.Contains("Confirm Network Change", c.Title); Assert.Contains("Revert", c.Title);
            Assert.Contains(before.Describe(kind), c.Message); Assert.DoesNotContain("write", backend.Events); return Yes(c);
        });
        Assert.True(result.Succeeded); Assert.True(NetworkValue.Same(before, backend.Current)); Assert.Null(store.Value);
    }
    [Fact]
    public async Task CancelRevertLeavesAllStateUnchangedAndMissingUndoNeverConfirms()
    {
        var backend = new FakeBackend { Current = ManualDns }; var previous = new NetworkChange(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, ManualDns);
        var store = new MemoryUndo { Value = previous }; var actions = new NetworkActions(backend, store);
        Assert.False((await actions.RevertAsync(true, No)).Succeeded);
        Assert.Same(ManualDns, backend.Current); Assert.Same(previous, store.Value); Assert.Equal(0, store.Saves);
        store.Value = null;
        Assert.False((await actions.RevertAsync(true, _ => throw new Exception("Must not confirm"))).Succeeded);
    }
    [Fact]
    public async Task StaleSettingDuringConfirmationIsNotOverwritten()
    {
        var backend = new FakeBackend { Current = AutomaticDns }; var store = new MemoryUndo();
        var result = await new NetworkActions(backend, store).ApplyAsync(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, ManualDns, true, c =>
        { backend.Current = new(Dns: DnsConfiguration.Parse("198.51.100.53")); return Yes(c); });
        Assert.False(result.Succeeded); Assert.Contains("changed since", result.Message); Assert.DoesNotContain("write", backend.Events); Assert.Null(store.Value);
    }
    [Fact]
    public async Task CannotPersistUndoPreventsWindowsMutation()
    {
        var backend = new FakeBackend { Current = AutomaticDns }; var store = new MemoryUndo { FailSave = true };
        var result = await new NetworkActions(backend, store).ApplyAsync(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, ManualDns, true, Yes);
        Assert.False(result.Succeeded); Assert.DoesNotContain("write", backend.Events); Assert.Same(AutomaticDns, backend.Current);
    }
    [Fact]
    public async Task PartialWriteFailureRestoresPreviousConfigurationAndPreviousUndo()
    {
        var previous = new NetworkChange(NetworkSetting.Dns, AdapterId, "Wi-Fi", ManualDns, AutomaticDns);
        var backend = new FakeBackend { Current = AutomaticDns, FailWrites = 1 }; var store = new MemoryUndo { Value = previous };
        var result = await new NetworkActions(backend, store).ApplyAsync(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, ManualDns, true, Yes);
        Assert.False(result.Succeeded); Assert.Contains("restored", result.Message); Assert.True(NetworkValue.Same(AutomaticDns, backend.Current)); Assert.Same(previous, store.Value);
    }
    [Fact]
    public async Task FailedRollbackRetainsDurableOriginalForRetry()
    {
        var backend = new FakeBackend { Current = AutomaticDns, FailWrites = 2 }; var store = new MemoryUndo();
        var actions = new NetworkActions(backend, store);
        Assert.False((await actions.ApplyAsync(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, ManualDns, true, Yes)).Succeeded);
        Assert.NotNull(store.Value); Assert.True(NetworkValue.Same(AutomaticDns, store.Value.Before));
        Assert.True((await actions.RevertAsync(true, Yes)).Succeeded); Assert.Null(store.Value);
    }
    [Fact]
    public async Task ConcurrentActionsCannotBypassOpenConfirmation()
    {
        var backend = new FakeBackend { Current = AutomaticDns }; var store = new MemoryUndo(); var actions = new NetworkActions(backend, store);
        var gate = new TaskCompletionSource<bool>();
        var first = actions.ApplyAsync(NetworkSetting.Dns, AdapterId, "Wi-Fi", AutomaticDns, ManualDns, true, _ => gate.Task);
        var second = await actions.FlushAsync(true, Yes);
        Assert.False(second.Succeeded); Assert.DoesNotContain("flush", backend.Events);
        gate.SetResult(false); Assert.False((await first).Succeeded);
    }
    [Fact]
    public void ProxyEditorPreservesAutomaticBypassAndOtherProtocols()
    {
        var current = new ProxyConfiguration(15, "http=old:80;https=old:443;socks=socks.local:1080", "<local>;*.local", "http://pac.local/config");
        var changed = ProxyEditor.Apply(current, new(true, "proxy.local", "8080"), new(false, "", ""));
        Assert.Equal(current.Flags, changed.Flags); Assert.Equal(current.Bypass, changed.Bypass); Assert.Equal(current.AutoConfigUrl, changed.AutoConfigUrl);
        Assert.Equal("socks=socks.local:1080;http=proxy.local:8080", changed.Server);
        Assert.False(ProxyEditor.CanEdit(current with { Server = "global:80" }));
        Assert.Throws<ArgumentException>(() => ProxyEditor.Apply(current, new(true, "bad/path", "80"), new(false, "", "")));
        Assert.Throws<ArgumentException>(() => ProxyEditor.Apply(current, new(true, "proxy", "65536"), new(false, "", "")));
    }
    [Theory]
    [InlineData("0")][InlineData("71")][InlineData("-1")][InlineData("0x100000000")][InlineData("fast")]
    public void ThrottlingRejectsInvalidInput(string input) => Assert.Throws<ArgumentException>(() => NetworkInput.ParseThrottling(input));
    [Fact]
    public void ThrottlingPreservesAbsentAndDisabledDistinction()
    {
        Assert.Null(NetworkInput.ParseThrottling("")); Assert.Equal(10u, NetworkInput.ParseThrottling("10"));
        Assert.Equal(uint.MaxValue, NetworkInput.ParseThrottling("0xFFFFFFFF"));
        Assert.Contains("absent", new ThrottlingConfiguration(null).Display);
    }
    [Fact]
    public async Task LatencyHasNoAutomaticCallsAndRejectsInvalidHosts()
    {
        var backend = new FakeBackend(); var actions = new NetworkActions(backend, new MemoryUndo());
        await Assert.ThrowsAsync<InvalidOperationException>(() => actions.TestLatencyAsync("example.test", false, true, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => actions.TestLatencyAsync("example.test", true, false, default));
        foreach (string host in new[] { "", "https://example.test", "example.test:80", "-t example.test", "example.test;whoami" })
            await Assert.ThrowsAsync<ArgumentException>(() => actions.TestLatencyAsync(host, true, true, default));
        Assert.Empty(backend.Events);
        Assert.Equal("fixture: three replies", await actions.TestLatencyAsync("192.0.2.1", true, true, default));
        Assert.Equal(new[] { "ping:192.0.2.1" }, backend.Events);
    }
    [Theory]
    [InlineData("example.test", 1)][InlineData("192.0.2.1", 0)]
    public async Task LatencySendsExactlyThreeToOneAddressWithNoLiveNetwork(string host, int resolutions)
    {
        var transport = new FakePing();
        string result = await new NetworkLatency(transport).RunAsync(host, default);
        Assert.Equal(resolutions, transport.Resolutions); Assert.Equal(3, transport.Pings);
        Assert.Equal(3, result.Split('\n').Length);
        Assert.Contains("3/3", result);
    }
    [Fact]
    public async Task CancelledLatencySendsNoFurtherPings()
    {
        using var cancellation = new CancellationTokenSource();
        var transport = new FakePing { AfterPing = () => cancellation.Cancel() };
        await Assert.ThrowsAsync<OperationCanceledException>(() => new NetworkLatency(transport).RunAsync("192.0.2.1", cancellation.Token));
        Assert.Equal(1, transport.Pings); Assert.Equal(0, transport.Resolutions);
    }
    private sealed class FakePing : INetworkPingTransport
    {
        public int Resolutions, Pings; public Action? AfterPing;
        public Task<System.Net.IPAddress> ResolveAsync(string host, CancellationToken token)
        { Resolutions++; return Task.FromResult(System.Net.IPAddress.Parse("192.0.2.1")); }
        public Task<string> SendAsync(System.Net.IPAddress address, CancellationToken token)
        { Assert.Equal("192.0.2.1", address.ToString()); Pings++; AfterPing?.Invoke(); return Task.FromResult("fixture reply"); }
    }
    [Fact]
    public void DnsCommandUsesStableGuidAndIndependentFamilyResetWithoutNetworkValidation()
    {
        if (!OperatingSystem.IsWindows()) return;
        var script = WindowsNetworkBackend.BuildDnsScript(Guid.Parse(AdapterId), new(new(true, []), new(false, ["2001:db8::53"])));
        Assert.Contains("InterfaceGuid", script); Assert.Contains("-AddressFamily IPv4", script); Assert.Contains("-AddressFamily IPv6", script);
        Assert.Contains("-ResetServerAddresses", script); Assert.Contains("-ServerAddresses @('2001:db8::53')", script);
        Assert.DoesNotContain("-Validate", script); Assert.DoesNotContain("Test-Connection", script);
    }
    [Fact]
    public void DurableUndoRoundTripsAbsentRegistryValueAndMixedDnsMode()
    {
        using var temp = new ScanFixture(); var store = new NetworkUndoStore(temp.Root);
        foreach (var kind in Enum.GetValues<NetworkSetting>())
        {
            var (before, after) = Values(kind); var change = new NetworkChange(kind, AdapterId, "Wi-Fi", before, after);
            store.Save(change); var reloaded = new NetworkUndoStore(temp.Root).Load();
            Assert.NotNull(reloaded); Assert.True(NetworkValue.Same(before, reloaded.Before)); Assert.True(NetworkValue.Same(after, reloaded.After));
        }
        store.Save(null); Assert.Null(store.Load());
    }
    private static (NetworkValue, NetworkValue) Values(NetworkSetting kind) => kind switch
    {
        NetworkSetting.Dns => (new(Dns: new(new(true, []), new(false, ["2001:db8::53"]))), ManualDns),
        NetworkSetting.Proxy => (new(Proxy: new(9, "http=old:80", "*.local;<local>", "http://pac.local")), new(Proxy: new(11, "http=new:81", "*.local;<local>", "http://pac.local"))),
        NetworkSetting.AdapterPower => (new(Power: new("PCI\\FIXTURE_0", true)), new(Power: new("PCI\\FIXTURE_0", false))),
        _ => (new(Throttling: new(null)), new(Throttling: new(uint.MaxValue)))
    };
    private sealed class MemoryUndo : INetworkUndoStore
    {
        public NetworkChange? Value; public int Saves; public bool FailSave;
        public NetworkChange? Load() => Value;
        public void Save(NetworkChange? change) { if (FailSave) throw new IOException("Read-only profile"); Saves++; Value = change; }
    }
    private sealed class FakeBackend : INetworkBackend
    {
        public NetworkValue Current = AutomaticDns; public List<string> Events = []; public Action? OnWrite; public int FailWrites;
        public Task<NetworkSnapshot> CaptureAsync() { Events.Add("capture"); return Task.FromResult(NetworkSnapshot.Empty); }
        public Task<NetworkValue> ReadAsync(NetworkSetting kind, string id) { Events.Add("read"); return Task.FromResult(Current); }
        public Task WriteAsync(NetworkSetting kind, string id, NetworkValue value)
        {
            Events.Add("write"); OnWrite?.Invoke(); Current = value;
            if (FailWrites-- > 0) throw new IOException("Simulated partial failure");
            return Task.CompletedTask;
        }
        public Task FlushDnsAsync() { Events.Add("flush"); return Task.CompletedTask; }
        public Task<string> PingAsync(string host, CancellationToken token) { Events.Add("ping:" + host); return Task.FromResult("fixture: three replies"); }
    }
}
