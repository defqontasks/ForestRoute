using System.Text.Json;

namespace ForestRoute.Core.Network;

public interface INetworkBackend
{
    Task<NetworkSnapshot> CaptureAsync();
    Task<NetworkValue> ReadAsync(NetworkSetting kind, string adapterId);
    Task WriteAsync(NetworkSetting kind, string adapterId, NetworkValue value);
    Task FlushDnsAsync();
    Task<string> PingAsync(string host, CancellationToken cancellationToken);
}
public sealed record NetworkChange(NetworkSetting Setting, string AdapterId, string AdapterName, NetworkValue Before, NetworkValue After);
public sealed record NetworkConfirmation(string Title, string Message, string Action);
public sealed record NetworkActionResult(bool Succeeded, string Message, bool NeedsAdministrator = false);
public interface INetworkUndoStore
{
    NetworkChange? Load();
    void Save(NetworkChange? change);
}

/// <summary>One durable, per-user undo record. A failed save prevents a Windows write.</summary>
public sealed class NetworkUndoStore(string? directory = null) : INetworkUndoStore
{
    private readonly string _path = Path.Combine(directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForestRoute"), "network-undo.json");
    private sealed record Envelope(int Version, string Machine, string User, NetworkChange Change);
    public NetworkChange? Load()
    {
        if (!File.Exists(_path)) return null;
        var saved = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(_path));
        if (saved is not { Version: 1 } || saved.Machine != Environment.MachineName || saved.User != Environment.UserName)
            throw new InvalidDataException("Saved network undo is not valid for this user and PC.");
        if (!Enum.IsDefined(saved.Change.Setting) || !saved.Change.Before.Available(saved.Change.Setting) || !saved.Change.After.Available(saved.Change.Setting))
            throw new InvalidDataException("Saved network undo is incomplete.");
        return saved.Change;
    }
    public void Save(NetworkChange? change)
    {
        if (change is null) { File.Delete(_path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, new Envelope(1, Environment.MachineName, Environment.UserName, change));
                stream.Flush(true);
            }
            File.Move(temporary, _path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

public sealed class NetworkActions(INetworkBackend backend, INetworkUndoStore undo)
{
    private int _busy;
    public NetworkChange? Previous => undo.Load();
    public static string SettingName(NetworkSetting kind) => kind switch
    {
        NetworkSetting.Dns => "DNS server assignment (IPv4 / IPv6)",
        NetworkSetting.Proxy => "Windows per-user LAN proxy (WinINet HTTP / HTTPS)",
        NetworkSetting.AdapterPower => "Allow the computer to turn off this device to save power (MSPower_DeviceEnable.Enable)",
        _ => @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\NetworkThrottlingIndex (REG_DWORD)"
    };
    public Task<NetworkActionResult> ApplyAsync(NetworkSetting kind, string adapterId, string adapterName, NetworkValue expected,
        NetworkValue desired, bool elevated, Func<NetworkConfirmation, Task<bool>> confirm) => Guard(async () =>
    {
        Validate(kind, desired);
        if (!expected.Available(kind)) return new(false, "Not available. Refresh to read the current setting.");
        if (kind != NetworkSetting.Proxy && !elevated) return AdminRequired();
        if (NetworkValue.Same(expected, desired)) return new(false, "This setting already has that value. Nothing was changed.");
        var current = await backend.ReadAsync(kind, adapterId);
        if (!NetworkValue.Same(current, expected)) return Stale();
        var change = new NetworkChange(kind, adapterId, adapterName, current, desired);
        string detail = kind switch
        {
            NetworkSetting.Dns => "This may interrupt name resolution. Address families with no listed servers use network DNS. No server validation or connectivity test is sent.",
            NetworkSetting.Proxy => "Applies to this Windows user's LAN proxy, not WinHTTP or app-specific proxies. Automatic proxy and bypass settings are preserved. Apps may need to reopen connections.",
            NetworkSetting.AdapterPower => "This changes this NIC's driver power-management setting. It may affect connectivity and battery use, especially on Modern Standby systems.",
            _ => "This is a local multimedia network-throttling registry setting. Its effect depends on Windows. Restart Windows yourself to apply it. No restart is started here."
        };
        if (!await confirm(new("Confirm Network Change", Describe(change) + "\n\n" + detail + "\n\nThe exact previous setting will be saved for Revert Last Change. No performance improvement is promised.", "Apply")))
            return Cancelled();
        if (!NetworkValue.Same(await backend.ReadAsync(kind, adapterId), current)) return Stale();
        var previous = undo.Load();
        undo.Save(change); // Persist BEFORE any mutation, including a partially failing write.
        try
        {
            await backend.WriteAsync(kind, adapterId, desired);
            if (!NetworkValue.Same(await backend.ReadAsync(kind, adapterId), desired)) throw new IOException("Windows did not retain the requested value.");
            return new(true, "Setting applied and verified. Revert Last Change restores the previous value." +
                (kind == NetworkSetting.NetworkThrottlingIndex ? " Restart Windows yourself to apply this registry setting." : ""));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            try
            {
                await backend.WriteAsync(kind, adapterId, current);
                if (!NetworkValue.Same(await backend.ReadAsync(kind, adapterId), current)) throw new IOException("Rollback verification failed.");
                undo.Save(previous);
                return new(false, "The change failed; the exact previous setting was restored. " + ex.Message);
            }
            catch (Exception rollback) when (rollback is not OutOfMemoryException)
            { return new(false, "The change failed and automatic restoration could not finish. The original setting remains saved; use Revert Last Change. " + ex.Message + " " + rollback.Message); }
        }
    });

    public Task<NetworkActionResult> FlushAsync(bool elevated, Func<NetworkConfirmation, Task<bool>> confirm) => Guard(async () =>
    {
        if (!elevated) return AdminRequired();
        if (!await confirm(new("Confirm Network Change — Flush DNS Cache", "Run Windows ipconfig /flushdns on this PC?\n\nThis clears the Windows DNS resolver cache. DNS server settings are unchanged. Windows cannot restore flushed cache entries; later lookups repopulate them. Your saved settings undo is kept. ForestRoute does not send a network test.", "Flush DNS cache"))) return Cancelled();
        await backend.FlushDnsAsync();
        return new(true, "Windows DNS resolver cache flushed. DNS server settings and saved undo are unchanged.");
    });

    public Task<NetworkActionResult> RevertAsync(bool elevated, Func<NetworkConfirmation, Task<bool>> confirm) => Guard(async () =>
    {
        var change = undo.Load();
        if (change is null) return new(false, "No previous change saved.");
        Validate(change.Setting, change.Before);
        if (change.Setting != NetworkSetting.Proxy && !elevated) return AdminRequired();
        var current = await backend.ReadAsync(change.Setting, change.AdapterId);
        if (!current.Available(change.Setting)) return new(false, "Not available. The saved setting is still retained.");
        string description = $"Restore {SettingName(change.Setting)}\nTarget: {change.AdapterName}\n\nCurrent: {current.Describe(change.Setting)}\nRestore: {change.Before.Describe(change.Setting)}\n\nThis restores the saved value, including automatic DNS or an absent registry value. Later changes to this setting will be replaced. Other settings are untouched.";
        if (change.Setting == NetworkSetting.NetworkThrottlingIndex) description += " Restart Windows yourself afterward.";
        if (!await confirm(new("Confirm Network Change — Revert Last Change", description, "Revert"))) return Cancelled();
        if (!NetworkValue.Same(await backend.ReadAsync(change.Setting, change.AdapterId), current)) return Stale();
        await backend.WriteAsync(change.Setting, change.AdapterId, change.Before);
        if (!NetworkValue.Same(await backend.ReadAsync(change.Setting, change.AdapterId), change.Before))
            return new(false, "Restoration could not be verified. The saved setting is retained; refresh and retry.");
        undo.Save(null);
        return new(true, "The exact previous setting was restored and verified." + (change.Setting == NetworkSetting.NetworkThrottlingIndex ? " Restart Windows yourself to apply it." : ""));
    });

    public async Task<string> TestLatencyAsync(string host, bool enabled, bool userStarted, CancellationToken token)
    {
        if (!enabled || !userStarted) throw new InvalidOperationException("Enable the test and explicitly press Test first.");
        return await backend.PingAsync(NetworkInput.Host(host), token);
    }
    internal static void Validate(NetworkSetting kind, NetworkValue value)
    {
        if (!value.Available(kind)) throw new ArgumentException("Not available.");
        if (kind == NetworkSetting.Dns)
        {
            foreach (var family in new[] { value.Dns!.IPv4, value.Dns.IPv6 })
            {
                if (family.Automatic != (family.Servers.Length == 0)) throw new ArgumentException("Invalid DNS assignment.");
                _ = NetworkInput.ParseDns(string.Join(",", family.Servers));
            }
            if (value.Dns!.IPv4.Servers.Any(x => System.Net.IPAddress.Parse(x).AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) ||
                value.Dns.IPv6.Servers.Any(x => System.Net.IPAddress.Parse(x).AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6))
                throw new ArgumentException("DNS address family does not match.");
        }
        if (kind == NetworkSetting.AdapterPower && string.IsNullOrWhiteSpace(value.Power!.InstanceName)) throw new ArgumentException("Unknown adapter power instance.");
        // Existing DWORD values outside the editor's range are valid undo values.
    }
    private async Task<NetworkActionResult> Guard(Func<Task<NetworkActionResult>> action)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return new(false, "Another network action is in progress.");
        try { return await action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return new(false, "Windows could not complete the action. Any saved undo is retained. " + ex.Message, ex is UnauthorizedAccessException); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }
    private static string Describe(NetworkChange c) => $"{SettingName(c.Setting)}\nTarget: {c.AdapterName}\n\nCurrent: {c.Before.Describe(c.Setting)}\nNew: {c.After.Describe(c.Setting)}";
    private static NetworkActionResult Cancelled() => new(false, "Cancelled. Nothing was changed.");
    private static NetworkActionResult Stale() => new(false, "The Windows setting changed since it was displayed. Refresh and review it again. Nothing was changed.");
    private static NetworkActionResult AdminRequired() => new(false, "This Windows setting requires administrator rights. Use Restart as administrator, then review and confirm the action again.", true);
}
