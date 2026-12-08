using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;

namespace ForestRoute.Core.Permissions;

public enum AdministratorStatus { Standard, Elevated, Unknown }
public enum AdministratorRestartResult { Started, Cancelled, Failed, AlreadyElevated, Unavailable, Busy }

/// <summary>Optional, user-requested elevation. Launch failure never ends the current session.</summary>
public sealed class AdministratorAccess
{
    private readonly Func<string?> _executablePath;
    private readonly Func<ProcessStartInfo, bool> _startProcess;
    private int _restarting;

    public AdministratorStatus Status { get; }
    public bool CanRestart => Status == AdministratorStatus.Standard;

    public AdministratorAccess() : this(DetectStatus(), () => Environment.ProcessPath, StartProcess) { }

    internal AdministratorAccess(AdministratorStatus status, Func<string?> executablePath,
        Func<ProcessStartInfo, bool> startProcess)
    {
        Status = status;
        _executablePath = executablePath;
        _startProcess = startProcess;
    }

    public static AdministratorStatus DetectStatus()
    {
        if (!OperatingSystem.IsWindows()) return AdministratorStatus.Unknown;
        try
        {
            // IsInRole checks the effective token: an administrator using a filtered
            // UAC token is Standard here, rather than being mistaken for elevated.
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
                ? AdministratorStatus.Elevated : AdministratorStatus.Standard;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or Win32Exception)
        {
            return AdministratorStatus.Unknown;
        }
    }

    public async Task<AdministratorRestartResult> RestartAsync(Action exitCurrentInstance)
    {
        if (Status == AdministratorStatus.Elevated) return AdministratorRestartResult.AlreadyElevated;
        if (!CanRestart) return AdministratorRestartResult.Unavailable;
        if (Interlocked.CompareExchange(ref _restarting, 1, 0) != 0) return AdministratorRestartResult.Busy;
        try
        {
            // Shell execution can wait for UAC. Keep the UI and current scan responsive.
            var result = await Task.Run(TryStartElevated);
            // Await resumes on the caller's UI context. Do not close/cancel anything
            // before Windows has successfully created the replacement process.
            if (result == AdministratorRestartResult.Started) exitCurrentInstance();
            return result;
        }
        finally { Interlocked.Exchange(ref _restarting, 0); }
    }

    private AdministratorRestartResult TryStartElevated()
    {
        try
        {
            string? executable = _executablePath();
            if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) ||
                !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                return AdministratorRestartResult.Failed;

            var start = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = true,
                Verb = "runas",
            };
            return _startProcess(start) ? AdministratorRestartResult.Started : AdministratorRestartResult.Failed;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED (UAC declined)
        {
            return AdministratorRestartResult.Cancelled;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or
            UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            return AdministratorRestartResult.Failed;
        }
    }

    private static bool StartProcess(ProcessStartInfo start)
    {
        using var process = Process.Start(start);
        return process is not null;
    }
}
