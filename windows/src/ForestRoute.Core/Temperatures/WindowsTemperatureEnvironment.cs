using System.Management;
using System.Runtime.Versioning;
using ForestRoute.Core.Permissions;
using Microsoft.Win32;

namespace ForestRoute.Core.Temperatures;

public static class VirtualMachineDetection
{
    public static bool IsVirtualMachine(bool hypervisorPresent, string? model, string? manufacturer)
    {
        string description = $"{model} {manufacturer}";
        // HypervisorPresent alone also describes physical Hyper-V/VBS hosts. Require a
        // guest model/vendor signature so those PCs can still read their real sensors.
        return new[] { "Virtual Machine", "VMware", "VirtualBox", "innotek", "KVM", "QEMU", "Xen", "Parallels", "Amazon EC2", "Google Compute Engine" }
            .Any(name => description.Contains(name, StringComparison.OrdinalIgnoreCase)) ||
            (hypervisorPresent && description.Contains("Virtual", StringComparison.OrdinalIgnoreCase));
    }
}

[SupportedOSPlatform("windows")]
public static class WindowsTemperatureEnvironment
{
    public static TemperatureService CreateService() => new(
        [new LibreHardwareMonitorSource(), new WindowsThermalZoneSource(), new StorageReliabilitySource()],
        () => Task.Run(Detect));

    public static TemperatureEnvironment Detect()
    {
        bool vm = false;
        string? issue = null;
        try
        {
            using var search = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\cimv2"),
                new ObjectQuery("SELECT HypervisorPresent, Model, Manufacturer FROM Win32_ComputerSystem"),
                new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), ReturnImmediately = true });
            using var systems = search.Get();
            foreach (ManagementObject system in systems)
                using (system) vm |= VirtualMachineDetection.IsVirtualMachine(system["HypervisorPresent"] as bool? == true,
                    system["Model"] as string, system["Manufacturer"] as string);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { issue = "Virtual machine detection is unavailable: " + ex.Message; }
        bool? pawnIo = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO", false);
            pawnIo = key is not null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { issue ??= "PawnIO installation could not be checked: " + ex.Message; }
        return new(vm, AdministratorAccess.DetectStatus() == AdministratorStatus.Elevated, pawnIo, issue,
            System.Runtime.Intrinsics.X86.X86Base.IsSupported);
    }
}
