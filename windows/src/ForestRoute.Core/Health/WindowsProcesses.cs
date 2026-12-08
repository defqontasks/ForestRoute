using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace ForestRoute.Core.Health;

[SupportedOSPlatform("windows")]
public sealed class WindowsProcesses
{
    private Dictionary<(int, long), (TimeSpan Cpu, long Timestamp, string? User)> _previous = [];
    private readonly string? _currentSid = GetCurrentSid();
    public string CurrentUser { get; } = $"{Environment.UserDomainName}\\{Environment.UserName}";

    public IReadOnlyList<ProcessSnapshot> Capture()
    {
        var result = new List<ProcessSnapshot>();
        var next = new Dictionary<(int, long), (TimeSpan, long, string?)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                int id = process.Id;
                string name;
                try { name = process.ProcessName; }
                catch (Exception ex) when (IsUnavailable(ex)) { continue; }
                long? started = null, memory = null;
                double? cpu = null;
                string? user = null;
                try { memory = process.WorkingSet64; } catch (Exception ex) when (IsUnavailable(ex)) { }
                try
                {
                    started = process.StartTime.ToUniversalTime().Ticks;
                    var key = (id, started.Value);
                    var time = process.TotalProcessorTime;
                    long now = Stopwatch.GetTimestamp();
                    if (_previous.TryGetValue(key, out var before))
                    {
                        double elapsed = Stopwatch.GetElapsedTime(before.Timestamp, now).TotalSeconds;
                        if (elapsed > 0 && time >= before.Cpu)
                            cpu = Math.Clamp((time - before.Cpu).TotalSeconds / elapsed / Environment.ProcessorCount * 100, 0, 100);
                        user = before.User;
                    }
                    user ??= ReadUser(id);
                    next[key] = (time, now, user);
                }
                catch (Exception ex) when (IsUnavailable(ex)) { }
                result.Add(new(id, name, started, cpu, memory, user));
            }
        }
        _previous = next;
        return result;
    }

    public void Reset() => _previous.Clear();

    private static string? GetCurrentSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value;
    }

    private string? ReadUser(int id)
    {
        using var handle = OpenProcess(0x1000, false, id); // QUERY_LIMITED_INFORMATION
        if (handle.IsInvalid || !OpenProcessToken(handle, 8, out var token)) return null;
        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
        {
            // Do not resolve arbitrary SIDs through a domain controller: this page is offline.
            string? sid = identity.User?.Value;
            return sid == _currentSid ? CurrentUser : sid switch
            {
                "S-1-5-18" => @"NT AUTHORITY\SYSTEM",
                "S-1-5-19" => @"NT AUTHORITY\LOCAL SERVICE",
                "S-1-5-20" => @"NT AUTHORITY\NETWORK SERVICE",
                _ => sid
            };
        }
    }

    internal static bool IsUnavailable(Exception ex) => ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException;
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}

public enum ProcessAction { CloseWindow, EndTask }
public sealed record ProcessActionResult(bool Succeeded, string Message);

[SupportedOSPlatform("windows")]
public sealed class ProcessActions
{
    public async Task<ProcessActionResult> ExecuteAsync(ProcessSnapshot target, ProcessAction action, bool advanced,
        Func<ProcessSnapshot, ProcessAction, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (!advanced) return new(false, "Process actions are available in Advanced only.");
        if (!target.CanEnd) return new(false, "This process cannot be ended from ForestRoute.");
        try
        {
            using var process = Process.GetProcessById(target.Id);
            // Hold the handle through confirmation and execution so a reused PID cannot become the target.
            _ = process.Handle;
            if (process.StartTime.ToUniversalTime().Ticks != target.StartedUtcTicks)
                return new(false, "The selected process has changed. Refresh and select it again.");
            if (!await confirm(target, action)) return new(false, "Cancelled. No action was taken.");
            if (process.HasExited) return new(false, "The process has already exited.");
            if (action == ProcessAction.CloseWindow)
                return process.CloseMainWindow()
                    ? new(true, "Close request sent. The application may ask you to save your work.")
                    : new(false, "This process has no responding main window. No close request was sent.");
            process.Kill(entireProcessTree: false);
            return new(true, "End task requested for the selected process.");
        }
        catch (Exception ex) when (WindowsProcesses.IsUnavailable(ex) || ex is ArgumentException)
        { return new(false, "Could not act on this process. It may have exited or Windows denied access. " + ex.Message); }
    }
}
