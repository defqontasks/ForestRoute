using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;

namespace ForestRoute.Core.Startup;

public sealed record StartupActionResult(bool Succeeded, string Message, bool NeedsAdministrator = false);
public sealed record OfficialCommand(string Executable, string Arguments);

public static class UninstallCommand
{
    // Do not feed registry text through cmd.exe, invent MSI product codes, or add silent flags.
    public static OfficialCommand? Parse(string supplied)
    {
        string text = Environment.ExpandEnvironmentVariables(supplied).Trim();
        if (text.Length == 0 || text.Contains('\0') || text.Contains('\n') || text.Contains('\r')) return null;
        string executable, arguments;
        if (text[0] == '"')
        {
            int end = text.IndexOf('"', 1);
            if (end < 2 || (end + 1 < text.Length && !char.IsWhiteSpace(text[end + 1]))) return null;
            executable = text[1..end]; arguments = text[(end + 1)..].TrimStart();
        }
        else
        {
            // An unquoted path with spaces is ambiguous. Do not guess which executable Windows intended.
            int end = text.IndexOfAny([' ', '\t']);
            executable = end < 0 ? text : text[..end]; arguments = end < 0 ? "" : text[end..].TrimStart();
        }
        if (executable.Equals("msiexec", StringComparison.OrdinalIgnoreCase) || executable.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
            executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe");
        if (!Path.IsPathFullyQualified(executable) || executable.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return new(executable, arguments);
    }
}

public interface IStartupActionsBackend
{
    InstalledApp? ReadApp(RegistryAddress address);
    void StartOfficialCommand(OfficialCommand command);
    StartupActionResult SetEnabled(StartupItem item, bool enabled);
}

public sealed class StartupActions(IStartupActionsBackend backend)
{
    private int _busy;
    public async Task<StartupActionResult> UninstallAsync(InstalledApp app, Func<InstalledApp, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return new(false, "Another action is in progress.");
        try
        {
            if (string.IsNullOrWhiteSpace(app.OfficialCommand)) return new(false, "No official uninstaller is registered for this app. Nothing was changed.");
            var command = UninstallCommand.Parse(app.OfficialCommand);
            if (command is null) return new(false, "The official uninstall command cannot be safely resolved to a local executable. Nothing was changed. Use Windows Installed apps to review this entry.");
            if (!await confirm(app)) return new(false, "Cancelled. Nothing was changed.");
            return await Task.Run(() =>
            {
                if (backend.ReadApp(app.Address) != app) return new StartupActionResult(false, "The app's registry entry changed. Refresh and review it again.");
                backend.StartOfficialCommand(command);
                return new StartupActionResult(true, "The official uninstaller was launched. Completion is controlled by that uninstaller; refresh after it finishes. ForestRoute did not delete app files.");
            });
        }
        catch (Exception ex) when (IsActionError(ex)) { return Failure(ex); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    public async Task<StartupActionResult> SetEnabledAsync(StartupItem item, bool enabled, bool advanced, bool elevated,
        Func<StartupItem, bool, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (!advanced) return new(false, "Startup changes are available in Advanced only.");
        if (item.Enabled is null) return new(false, "This item's configuration is not available. Nothing was changed.");
        if (item.Enabled == enabled) return new(false, "This item already has that configuration. Nothing was changed.");
        if (item.RequiresAdmin && !elevated) return new(false, "Changing this item requires administrator rights. Restart as administrator, then review and confirm the change again.", true);
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return new(false, "Another action is in progress.");
        try
        {
            if (!await confirm(item, enabled)) return new(false, "Cancelled. Nothing was changed.");
            return await Task.Run(() => backend.SetEnabled(item, enabled));
        }
        catch (Exception ex) when (IsActionError(ex)) { return Failure(ex); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    internal static bool IsActionError(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException or
        Win32Exception or COMException or InvalidOperationException or ArgumentException or NotSupportedException or System.Management.ManagementException;
    private static StartupActionResult Failure(Exception ex) => new(false, "Windows could not complete the action. Refresh to check the current state. " + ex.Message,
        ex is UnauthorizedAccessException or SecurityException || ex.HResult == unchecked((int)0x80070005));
}
