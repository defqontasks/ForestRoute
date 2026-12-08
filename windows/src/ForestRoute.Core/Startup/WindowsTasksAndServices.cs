using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Xml;
using System.Xml.Linq;

namespace ForestRoute.Core.Startup;

public static class ScheduledTaskParser
{
    public static StartupItem? Parse(string path, string name, string xml, bool? enabled)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var doc = XDocument.Load(reader);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var triggers = doc.Root?.Element(ns + "Triggers")?.Elements().ToArray() ?? [];
        bool boot = triggers.Any(t => t.Name == ns + "BootTrigger"), logon = triggers.Any(t => t.Name == ns + "LogonTrigger");
        if (!boot && !logon) return null;
        var actions = doc.Root?.Element(ns + "Actions")?.Elements().Select(a => a.Name == ns + "Exec"
            ? ((string?)a.Element(ns + "Command") + " " + (string?)a.Element(ns + "Arguments")).Trim()
            : a.Name.LocalName + " (Windows task action)") ?? [];
        return new(path, name, StartupKind.ScheduledTask, boot && logon ? "Task · startup + logon" : boot ? "Task · startup" : "Task · logon",
            path + " — " + string.Join("; ", actions), enabled, false, xml);
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsTasksAndServices
{
    public Inventory<StartupItem> ReadTasks(CancellationToken token = default)
    {
        var items = new List<StartupItem>(); var issues = new List<string>();
        object? scheduler = null, root = null;
        try
        {
            scheduler = ConnectScheduler();
            root = ((dynamic)scheduler).GetFolder(@"\");
            ReadFolder(root, @"\", 0);
        }
        catch (Exception ex) when (Unavailable(ex)) { issues.Add("Task Scheduler: Not available. " + ex.Message); }
        finally { Release(root); Release(scheduler); }
        return new(items, issues);

        void ReadFolder(dynamic folder, string path, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 64) { issues.Add($"Task folder {path}: nesting limit reached."); return; }
            object? tasks = null, children = null;
            try
            {
                try
                {
                    tasks = folder.GetTasks(1); // TASK_ENUM_HIDDEN: do not omit hidden registered tasks.
                    int count = ((dynamic)tasks).Count;
                    for (int i = 1; i <= count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        object? task = null;
                        string label = $"{path} item {i}";
                        try
                        {
                            task = ((dynamic)tasks)[i];
                            dynamic current = task;
                            label = current.Path;
                            string name = current.Name, xml = current.Xml;
                            bool? enabled = null;
                            try { enabled = current.Enabled; }
                            catch (Exception ex) when (Unavailable(ex)) { issues.Add($"Task {label} enabled state: Not available. {ex.Message}"); }
                            if (ScheduledTaskParser.Parse(label, name, xml, enabled) is { } row) items.Add(row);
                        }
                        catch (Exception ex) when (Unavailable(ex)) { issues.Add($"Task {label}: Not available. {ex.Message}"); }
                        finally { Release(task); }
                    }
                }
                catch (Exception ex) when (Unavailable(ex)) { issues.Add($"Tasks in {path}: Not available. {ex.Message}"); }
                children = folder.GetFolders(0);
                int folders = ((dynamic)children).Count;
                for (int i = 1; i <= folders; i++)
                {
                    object? child = null;
                    try { child = ((dynamic)children)[i]; ReadFolder(child, ((dynamic)child).Path, depth + 1); }
                    catch (Exception ex) when (Unavailable(ex)) { issues.Add($"Task subfolder in {path}: Not available. {ex.Message}"); }
                    finally { Release(child); }
                }
            }
            catch (Exception ex) when (Unavailable(ex)) { issues.Add($"Task folder {path}: Not available. {ex.Message}"); }
            finally { Release(tasks); Release(children); }
        }
    }

    public Inventory<StartupItem> ReadServices(CancellationToken token = default)
    {
        var items = new List<StartupItem>(); var issues = new List<string>();
        try
        {
            using var query = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\cimv2"),
                new ObjectQuery("SELECT Name, DisplayName, PathName, StartMode, State FROM Win32_Service"),
                new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(5), ReturnImmediately = true, Rewindable = false });
            using var services = query.Get();
            foreach (ManagementObject service in services)
            {
                token.ThrowIfCancellationRequested();
                using (service)
                {
                    try
                    {
                        string id = service.Path.RelativePath, name = service["Name"] as string ?? id;
                        string display = service["DisplayName"] as string ?? name;
                        string path = service["PathName"] as string ?? "";
                        string? mode = service["StartMode"] as string, state = service["State"] as string;
                        bool? enabled = mode switch { "Auto" or "Manual" => true, "Disabled" => false, _ => null };
                        items.Add(new(id, display, StartupKind.Service, name, path, enabled, true, mode + "\n" + path,
                            StartMode: mode, RuntimeStatus: state));
                    }
                    catch (Exception ex) when (Unavailable(ex)) { issues.Add("A service could not be read: " + ex.Message); }
                }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { issues.Add("Services: Not available. " + ex.Message); }
        return new(items, issues);
    }

    public StartupActionResult ChangeTask(StartupItem item, bool enabled)
    {
        object? scheduler = null, root = null, task = null;
        try
        {
            scheduler = ConnectScheduler(); root = ((dynamic)scheduler).GetFolder(@"\"); task = ((dynamic)root).GetTask(item.Id);
            dynamic current = task;
            if ((string)current.Xml != item.Fingerprint || (bool)current.Enabled != item.Enabled)
                return new(false, "The scheduled task changed. Refresh and review it again.");
            current.Enabled = enabled;
            return (bool)current.Enabled == enabled ? new(true, "Scheduled task configuration updated. Any running instance was left running.")
                : new(false, "Windows did not confirm the new task setting. Refresh to check its state.");
        }
        finally { Release(task); Release(root); Release(scheduler); }
    }

    public StartupActionResult ChangeService(StartupItem item, bool enabled)
    {
        using var service = new ManagementObject(new ManagementScope(@"\\.\root\cimv2"), new ManagementPath(item.Id),
            new ObjectGetOptions { Timeout = TimeSpan.FromSeconds(5) });
        service.Get();
        if ($"{service["StartMode"]}\n{service["PathName"]}" != item.Fingerprint)
            return new(false, "The service configuration changed. Refresh and review it again.");
        using var parameters = service.GetMethodParameters("ChangeStartMode");
        parameters["StartMode"] = enabled ? "Manual" : "Disabled";
        using var result = service.InvokeMethod("ChangeStartMode", parameters, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(10) });
        if (result?["ReturnValue"] is not uint code) return new(false, "Windows did not return a service result. Refresh to check its state.");
        if (code != 0) return new(false, $"Windows refused the service change (code {code}).", code == 2);
        service.Get();
        return (string?)service["StartMode"] == (enabled ? "Manual" : "Disabled")
            ? new(true, $"Service start mode changed to {(enabled ? "Manual" : "Disabled")}. The service was neither started nor stopped.")
            : new(false, "Windows accepted the request but the new mode could not be verified. Refresh to check its state.");
    }

    private static object ConnectScheduler()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new NotSupportedException("Task Scheduler is unavailable.");
        var scheduler = Activator.CreateInstance(type) ?? throw new NotSupportedException("Task Scheduler is unavailable.");
        try { ((dynamic)scheduler).Connect(); return scheduler; } // No remote host or credentials.
        catch { Release(scheduler); throw; }
    }
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
    private static bool Unavailable(Exception ex) => StartupActions.IsActionError(ex) || ex is XmlException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;
}

[SupportedOSPlatform("windows")]
public sealed class WindowsStartupBackend : IStartupActionsBackend
{
    public InstalledApp? ReadApp(RegistryAddress address) => new WindowsAppRegistry().ReadApp(address);
    public void StartOfficialCommand(OfficialCommand command) => WindowsAppRegistry.StartOfficialCommand(command);
    public StartupActionResult SetEnabled(StartupItem item, bool enabled) => item.Kind switch
    {
        StartupKind.Run => WindowsStartupSources.ChangeRun(item, enabled),
        StartupKind.StartupFolder => WindowsStartupSources.ChangeFile(item, enabled),
        StartupKind.ScheduledTask => new WindowsTasksAndServices().ChangeTask(item, enabled),
        StartupKind.Service => new WindowsTasksAndServices().ChangeService(item, enabled),
        _ => new(false, "Unsupported startup source. Nothing was changed.")
    };
}
