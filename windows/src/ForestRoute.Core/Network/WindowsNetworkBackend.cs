using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace ForestRoute.Core.Network;

[SupportedOSPlatform("windows")]
public sealed class WindowsNetworkBackend : INetworkBackend
{
    internal const string ThrottlingPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    public Task<NetworkSnapshot> CaptureAsync() => Task.Run(() =>
    {
        var issues = new List<string>();
        var adapters = new List<NetworkAdapterInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                     (n.Supports(NetworkInterfaceComponent.IPv4) || n.Supports(NetworkInterfaceComponent.IPv6))))
        {
            if (!Guid.TryParse(nic.Id, out var id)) continue;
            string[] dns = []; DnsConfiguration? configuration = null; AdapterPowerConfiguration? power = null;
            var errors = new List<string>();
            try { dns = nic.GetIPProperties().DnsAddresses.Select(a => a.ToString()).ToArray(); }
            catch (Exception ex) { errors.Add("DNS servers: Not available. " + ex.Message); }
            try { configuration = ReadDns(id); }
            catch (Exception ex) { errors.Add("DNS assignment: Not available. " + ex.Message); }
            try { power = ReadPower(id); }
            catch (Exception ex) { errors.Add("Adapter power: Not available. " + ex.Message); }
            adapters.Add(new(id.ToString("B"), nic.Name, nic.Description, nic.OperationalStatus.ToString(), dns, configuration, power, string.Join("\n", errors)));
        }
        ProxyConfiguration? proxy = null; bool proxyEditable = false;
        ThrottlingConfiguration? throttling = null;
        try { proxy = WindowsProxy.Read(); proxyEditable = WindowsProxy.IsEditable() && ProxyEditor.CanEdit(proxy); }
        catch (Exception ex) { issues.Add("Windows per-user LAN proxy: Not available. " + ex.Message); }
        try { throttling = ReadThrottling(); }
        catch (Exception ex) { issues.Add("NetworkThrottlingIndex: Not available. " + ex.Message); }
        return new NetworkSnapshot(adapters.OrderByDescending(n => n.Status == "Up").ThenBy(n => n.Name).ToArray(), proxy, proxyEditable, throttling, issues.ToArray());
    });

    public Task<NetworkValue> ReadAsync(NetworkSetting kind, string adapterId) => Task.Run(() => kind switch
    {
        NetworkSetting.Dns => new NetworkValue(Dns: ReadDns(Resolve(adapterId).Id)),
        NetworkSetting.Proxy => new NetworkValue(Proxy: WindowsProxy.Read()),
        NetworkSetting.AdapterPower => new NetworkValue(Power: ReadPower(Resolve(adapterId).Id)),
        NetworkSetting.NetworkThrottlingIndex => new NetworkValue(Throttling: ReadThrottling()),
        _ => throw new ArgumentException("Unknown Windows setting.")
    });

    public async Task WriteAsync(NetworkSetting kind, string adapterId, NetworkValue value)
    {
        NetworkActions.Validate(kind, value);
        switch (kind)
        {
            case NetworkSetting.Dns:
                var adapter = Resolve(adapterId);
                // The command rechecks GUID → index inside the same PowerShell process. No user-supplied shell code.
                await RunProcessAsync(PowerShellPath, ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
                    Convert.ToBase64String(Encoding.Unicode.GetBytes(BuildDnsScript(adapter.Id, value.Dns!)))]);
                break;
            case NetworkSetting.Proxy: await Task.Run(() => WindowsProxy.Write(value.Proxy!)); break;
            case NetworkSetting.AdapterPower: await Task.Run(() => WritePower(Resolve(adapterId).Id, value.Power!)); break;
            case NetworkSetting.NetworkThrottlingIndex: await Task.Run(() => WriteThrottling(value.Throttling!)); break;
        }
    }
    public Task FlushDnsAsync() => RunProcessAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ipconfig.exe"), ["/flushdns"]);

    internal static string BuildDnsScript(Guid id, DnsConfiguration configuration)
    {
        NetworkActions.Validate(NetworkSetting.Dns, new(Dns: configuration));
        var script = new StringBuilder("$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; ");
        script.Append($"$nic=@(Get-NetAdapter -IncludeHidden | Where-Object {{ $_.InterfaceGuid -eq [guid]'{id:D}' }}); if($nic.Count -ne 1){{throw 'Adapter not available'}}; ");
        Append("IPv4", configuration.IPv4); Append("IPv6", configuration.IPv6);
        return script.ToString();
        void Append(string family, DnsFamily value)
        {
            if (value.Servers.Any(x => IPAddress.Parse(x).AddressFamily != (family == "IPv4" ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6)))
                throw new ArgumentException("DNS address family does not match.");
            script.Append($"$dns=Get-DnsClientServerAddress -InterfaceIndex $nic[0].InterfaceIndex -AddressFamily {family}; if(!$dns){{throw '{family} DNS not available'}}; $dns | Set-DnsClientServerAddress ");
            // -Validate is deliberately absent: it would contact the DNS servers.
            script.Append(value.Automatic ? "-ResetServerAddresses" : "-ServerAddresses @(" + string.Join(",", value.Servers.Select(x => "'" + IPAddress.Parse(x) + "'")) + ")");
            script.Append(" -Confirm:$false -ErrorAction Stop; ");
        }
    }
    private static string PowerShellPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
    private static async Task RunProcessAsync(string executable, string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Windows command could not start.");
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(true); await process.WaitForExitAsync();
            throw new IOException("Windows command timed out. The saved previous setting is retained.");
        }
        string stdout = await output, stderr = await error;
        if (process.ExitCode != 0) throw new IOException($"{Path.GetFileName(executable)} exited {process.ExitCode}. {stderr} {stdout}");
    }
    private static (Guid Id, NetworkInterface Nic) Resolve(string adapterId)
    {
        var id = Guid.Parse(adapterId);
        var nic = NetworkInterface.GetAllNetworkInterfaces().SingleOrDefault(n => Guid.TryParse(n.Id, out var candidate) && candidate == id)
            ?? throw new IOException("The selected adapter is no longer available.");
        return (id, nic);
    }
    private static DnsConfiguration ReadDns(Guid id) => new(ReadFamily("Tcpip", id), ReadFamily("Tcpip6", id));
    private static DnsFamily ReadFamily(string service, Guid id)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{service}\Parameters\Interfaces\{id:B}")
            ?? throw new IOException($"{service} adapter configuration is not available.");
        object? raw = key.GetValue("NameServer", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw is not null && raw is not string) throw new IOException("Unsupported DNS registry value type.");
        string text = (raw as string ?? "").Trim();
        var servers = NetworkInput.ParseDns(string.Join(",", text.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)));
        return new(servers.Length == 0, servers);
    }
    private static ManagementObjectCollection Query(string scope, string query)
    {
        using var search = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(query),
            new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(5), ReturnImmediately = false });
        return search.Get();
    }
    private static string? PnpId(Guid id)
    {
        using var entries = Query(@"\\.\root\cimv2", "SELECT GUID, PNPDeviceID FROM Win32_NetworkAdapter");
        foreach (ManagementObject entry in entries)
        {
            using (entry)
                if (Guid.TryParse(entry["GUID"] as string, out var candidate) && candidate == id) return entry["PNPDeviceID"] as string;
        }
        return null;
    }
    private static bool MatchesDevice(string instance, string pnp) => instance.Equals(pnp, StringComparison.OrdinalIgnoreCase) ||
        instance.StartsWith(pnp + "_", StringComparison.OrdinalIgnoreCase) && uint.TryParse(instance[(pnp.Length + 1)..], out _);
    private static AdapterPowerConfiguration? ReadPower(Guid id)
    {
        string? pnp = PnpId(id);
        if (pnp is null) return null;
        using var entries = Query(@"\\.\root\wmi", "SELECT InstanceName, Enable FROM MSPower_DeviceEnable");
        var matches = new List<AdapterPowerConfiguration>();
        foreach (ManagementObject entry in entries)
            using (entry)
                if (entry["InstanceName"] is string instance && MatchesDevice(instance, pnp) && entry["Enable"] is bool enabled)
                    matches.Add(new(instance, enabled));
        return matches.Count == 1 ? matches[0] : null; // Ambiguous/unsupported driver: never guess.
    }
    private static void WritePower(Guid id, AdapterPowerConfiguration value)
    {
        var current = ReadPower(id);
        if (current is null || current.InstanceName != value.InstanceName) throw new IOException("The adapter power-management instance changed or is not available.");
        using var entries = Query(@"\\.\root\wmi", "SELECT * FROM MSPower_DeviceEnable");
        foreach (ManagementObject entry in entries)
            using (entry)
                if ((string?)entry["InstanceName"] == value.InstanceName)
                { entry["Enable"] = value.Enabled; entry.Put(new PutOptions { Timeout = TimeSpan.FromSeconds(10) }); return; }
        throw new IOException("The adapter power-management setting is not available.");
    }
    private static ThrottlingConfiguration ReadThrottling()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(ThrottlingPath) ?? throw new IOException("SystemProfile is not available.");
        object? value = key.GetValue("NetworkThrottlingIndex");
        if (value is null) return new(null);
        if (key.GetValueKind("NetworkThrottlingIndex") != RegistryValueKind.DWord || value is not int number)
            throw new IOException("NetworkThrottlingIndex is not a REG_DWORD. It cannot be edited safely.");
        return new(unchecked((uint)number));
    }
    private static void WriteThrottling(ThrottlingConfiguration value)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(ThrottlingPath, true) ?? throw new IOException("SystemProfile is not available.");
        if (value.Value is uint number) key.SetValue("NetworkThrottlingIndex", unchecked((int)number), RegistryValueKind.DWord);
        else key.DeleteValue("NetworkThrottlingIndex", false);
        key.Flush();
    }
    public Task<string> PingAsync(string host, CancellationToken cancellationToken) =>
        new NetworkLatency(new WindowsPingTransport()).RunAsync(host, cancellationToken);
}
