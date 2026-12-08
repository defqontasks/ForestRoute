using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace ForestRoute.Core.Network;

public enum NetworkSetting { Dns, Proxy, AdapterPower, NetworkThrottlingIndex }
public sealed record DnsFamily(bool Automatic, string[] Servers);
public sealed record DnsConfiguration(DnsFamily IPv4, DnsFamily IPv6)
{
    public string EditText => string.Join(", ", IPv4.Servers.Concat(IPv6.Servers));
    public string Description => $"IPv4: {Describe(IPv4)}; IPv6: {Describe(IPv6)}";
    private static string Describe(DnsFamily family) => family.Automatic ? "automatic (network DNS)" : string.Join(", ", family.Servers);
    public static DnsConfiguration Parse(string text)
    {
        var addresses = NetworkInput.ParseDns(text);
        string[] v4 = addresses.Where(x => IPAddress.Parse(x).AddressFamily == AddressFamily.InterNetwork).ToArray();
        string[] v6 = addresses.Where(x => IPAddress.Parse(x).AddressFamily == AddressFamily.InterNetworkV6).ToArray();
        return new(new(v4.Length == 0, v4), new(v6.Length == 0, v6));
    }
}
public sealed record ProxyConfiguration(int Flags, string Server, string Bypass, string AutoConfigUrl)
{
    public bool ManualEnabled => (Flags & 2) != 0;
    public string AutomaticText => $"Auto-detect: {((Flags & 8) != 0 ? "On" : "Off")}; setup script: {((Flags & 4) != 0 ? AutoConfigUrl : "Off")}";
}
public sealed record AdapterPowerConfiguration(string InstanceName, bool Enabled);
public sealed record ThrottlingConfiguration(uint? Value)
{
    public string Display => Value is null ? "Not configured (value absent)" : $"{Value} (0x{Value:X8})";
}
public sealed record NetworkValue(DnsConfiguration? Dns = null, ProxyConfiguration? Proxy = null,
    AdapterPowerConfiguration? Power = null, ThrottlingConfiguration? Throttling = null)
{
    public bool Available(NetworkSetting kind) => kind switch
    {
        NetworkSetting.Dns => Dns is not null, NetworkSetting.Proxy => Proxy is not null,
        NetworkSetting.AdapterPower => Power is not null, NetworkSetting.NetworkThrottlingIndex => Throttling is not null, _ => false
    };
    public string Describe(NetworkSetting kind) => kind switch
    {
        NetworkSetting.Dns => Dns?.Description ?? "Not available",
        NetworkSetting.Proxy when Proxy is not null => $"Manual proxy: {(Proxy.ManualEnabled ? "On" : "Off")}; servers: {Proxy.Server}\n{Proxy.AutomaticText}\nBypass: {Proxy.Bypass}",
        NetworkSetting.AdapterPower => Power is null ? "Not available" : Power.Enabled ? "Enabled" : "Disabled",
        NetworkSetting.NetworkThrottlingIndex => Throttling?.Display ?? "Not available", _ => "Not available"
    };
    public static bool Same(NetworkValue a, NetworkValue b) => JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);
}
public sealed record NetworkAdapterInfo(string Id, string Name, string Description, string Status, string[] DnsServers,
    DnsConfiguration? Dns, AdapterPowerConfiguration? Power, string? Issue = null)
{
    public string DisplayName => $"{Name} · {Status}";
    public string DnsText => DnsServers.Length == 0 ? "Not available — no DNS servers reported" : string.Join("\n", DnsServers);
}
public sealed record NetworkSnapshot(NetworkAdapterInfo[] Adapters, ProxyConfiguration? Proxy, bool ProxyEditable,
    ThrottlingConfiguration? Throttling, string[] Issues)
{
    public static NetworkSnapshot Empty { get; } = new([], null, false, null, []);
    public static NetworkSnapshot ParseFixture(string json) => JsonSerializer.Deserialize<NetworkSnapshot>(json,
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new FormatException("Invalid network snapshot.");
}
public static class NetworkInput
{
    public static string[] ParseDns(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var result = new List<string>();
        foreach (string part in text.Split(','))
        {
            string value = part.Trim();
            if (!IPAddress.TryParse(value, out var address) || value.Contains('[') || value.Contains(']') ||
                (!value.Contains(':') && (value.Split('.').Length != 4 || value.Split('.').Any(p => p.Length == 0 || p.Any(c => c < '0' || c > '9')))) ||
                address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast) ||
                address.IsIPv6Multicast || (address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes()[0] >= 224))
                throw new ArgumentException("Enter valid IPv4 or IPv6 DNS addresses separated by commas, or leave empty for network DNS.");
            if (result.Contains(address.ToString())) throw new ArgumentException("Each DNS server must be listed only once.");
            result.Add(address.ToString());
        }
        if (result.Count > 16) throw new ArgumentException("Enter at most 16 DNS servers.");
        return result.ToArray();
    }
    public static uint? ParseThrottling(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!uint.TryParse(hex ? text[2..] : text, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out uint value) || (value != uint.MaxValue && (value < 1 || value > 70)))
            throw new ArgumentException("NetworkThrottlingIndex accepts 1–70, 0xFFFFFFFF (disabled), or empty to remove the value.");
        return value;
    }
    public static string Host(string text)
    {
        text = text.Trim();
        if (text.Length is 0 or > 253 || text.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or ';' or '@') ||
            Uri.CheckHostName(text) == UriHostNameType.Unknown)
            throw new ArgumentException("Enter a host name or IP address only (no URL, port or path).");
        return text;
    }
}

public sealed record ProxyEndpoint(bool Enabled, string Server, string Port);
public static class ProxyEditor
{
    // Global proxy strings have semantics for other protocols. Display them, but do not rewrite them.
    public static bool CanEdit(ProxyConfiguration value) => string.IsNullOrWhiteSpace(value.Server) ||
        value.Server.Split(';', StringSplitOptions.RemoveEmptyEntries).All(p =>
            p.Split('=', 2) is { Length: 2 } pair && new[] { "http", "https", "ftp", "socks" }.Contains(pair[0].Trim().ToLowerInvariant())) &&
        value.Server.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')[0].Trim().ToLowerInvariant()).Distinct().Count() ==
        value.Server.Split(';', StringSplitOptions.RemoveEmptyEntries).Length;

    public static ProxyEndpoint Get(ProxyConfiguration value, string protocol)
    {
        string server = value.Server.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(p => p.TrimStart().StartsWith(protocol + "=", StringComparison.OrdinalIgnoreCase))?.Split('=', 2)[1].Trim() ?? "";
        if (!value.Server.Contains('=')) server = value.Server;
        int colon = server.LastIndexOf(':');
        return new(value.ManualEnabled && server.Length > 0, colon < 0 ? server : server[..colon].Trim('[', ']'), colon < 0 ? "" : server[(colon + 1)..]);
    }
    public static ProxyConfiguration Apply(ProxyConfiguration current, ProxyEndpoint http, ProxyEndpoint https)
    {
        if (!CanEdit(current)) throw new InvalidOperationException("This proxy format is read-only. Use Windows proxy settings.");
        var parts = current.Server.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(p =>
            !p.TrimStart().StartsWith("http=", StringComparison.OrdinalIgnoreCase) && !p.TrimStart().StartsWith("https=", StringComparison.OrdinalIgnoreCase)).ToList();
        // Enabling manual mode would also enable previously dormant FTP/SOCKS entries.
        if (!current.ManualEnabled && parts.Count > 0 && (http.Enabled || https.Enabled))
            throw new InvalidOperationException("Other dormant proxy protocols exist. Edit this configuration in Windows proxy settings.");
        Add("http", http); Add("https", https);
        bool enabled = http.Enabled || https.Enabled || (current.ManualEnabled && parts.Count > 0);
        return current with { Flags = enabled ? current.Flags | 3 : (current.Flags & ~2) | 1, Server = string.Join(";", parts) };
        void Add(string protocol, ProxyEndpoint endpoint)
        {
            if (!endpoint.Enabled) return;
            string host = NetworkInput.Host(endpoint.Server);
            if (!ushort.TryParse(endpoint.Port, NumberStyles.None, CultureInfo.InvariantCulture, out ushort port) || port == 0)
                throw new ArgumentException("An enabled proxy needs a port from 1 to 65535.");
            parts.Add($"{protocol}={(host.Contains(':') ? "[" + host + "]" : host)}:{port}");
        }
    }
}
