using System.Net;
using System.Net.NetworkInformation;

namespace ForestRoute.Core.Network;

public interface INetworkPingTransport
{
    Task<IPAddress> ResolveAsync(string host, CancellationToken token);
    Task<string> SendAsync(IPAddress address, CancellationToken token);
}

/// <summary>One explicit test, one resolution, exactly three ping attempts unless cancelled.</summary>
public sealed class NetworkLatency(INetworkPingTransport transport)
{
    public async Task<string> RunAsync(string host, CancellationToken token)
    {
        host = NetworkInput.Host(host);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        IPAddress address = IPAddress.TryParse(host, out var literal) ? literal : await transport.ResolveAsync(host, timeout.Token);
        var lines = new List<string>();
        for (int i = 1; i <= 3; i++)
        {
            timeout.Token.ThrowIfCancellationRequested();
            try { lines.Add($"{i}/3 · {address}: {await transport.SendAsync(address, timeout.Token)}"); }
            catch (PingException ex) { lines.Add($"{i}/3 · {address}: {ex.InnerException?.Message ?? ex.Message}"); }
        }
        return string.Join("\n", lines);
    }
}
internal sealed class WindowsPingTransport : INetworkPingTransport
{
    public async Task<IPAddress> ResolveAsync(string host, CancellationToken token) =>
        (await Dns.GetHostAddressesAsync(host, token)).FirstOrDefault() ?? throw new IOException("No address was returned for that host.");
    public async Task<string> SendAsync(IPAddress address, CancellationToken token)
    {
        using var ping = new Ping();
        var reply = await ping.SendPingAsync(address, TimeSpan.FromSeconds(2), new byte[32], null, token);
        return reply.Status == IPStatus.Success ? reply.RoundtripTime + " ms" : reply.Status.ToString();
    }
}
