using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace ForestRoute.Core.Network;

/// <summary>Default LAN connection only. Never fetches PAC files or performs proxy discovery.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsProxy
{
    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct OptionValue { [FieldOffset(0)] public int Number; [FieldOffset(0)] public IntPtr Text; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Option { public int Id; public OptionValue Value; }
    [StructLayout(LayoutKind.Sequential)]
    private struct OptionList { public int Size; public IntPtr Connection; public int Count; public int Error; public IntPtr Options; }
    [DllImport("wininet.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InternetQueryOptionW(IntPtr handle, int option, ref OptionList list, ref int size);
    [DllImport("wininet.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InternetSetOptionW(IntPtr handle, int option, ref OptionList list, int size);
    [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Notify(IntPtr handle, int option, IntPtr buffer, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);

    public static ProxyConfiguration Read()
    {
        int stride = Marshal.SizeOf<Option>();
        IntPtr memory = Marshal.AllocHGlobal(stride * 4);
        try
        {
            // FLAGS_UI retains the configured auto-detect bit (FLAGS can reflect runtime detection state).
            for (int i = 0; i < 4; i++) Marshal.StructureToPtr(new Option { Id = new[] { 10, 2, 3, 4 }[i] }, memory + i * stride, false);
            var list = new OptionList { Size = Marshal.SizeOf<OptionList>(), Count = 4, Options = memory };
            int size = list.Size;
            if (!InternetQueryOptionW(IntPtr.Zero, 75, ref list, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var options = Enumerable.Range(0, 4).Select(i => Marshal.PtrToStructure<Option>(memory + i * stride)).ToArray();
            try { return new(options[0].Value.Number, String(options[1]), String(options[2]), String(options[3])); }
            finally { foreach (var option in options.Skip(1)) if (option.Value.Text != IntPtr.Zero) GlobalFree(option.Value.Text); }
        }
        finally { Marshal.FreeHGlobal(memory); }
    }
    private static string String(Option option) => Marshal.PtrToStringUni(option.Value.Text) ?? "";
    public static bool IsEditable()
    {
        using var machine = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\Internet Settings");
        if (machine?.GetValue("ProxySettingsPerUser") is int perUser && perUser == 0) return false;
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var panel = root.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Internet Explorer\Control Panel");
            if (panel?.GetValue("Proxy") is int locked && locked != 0 || panel?.GetValue("Autoconfig") is int auto && auto != 0) return false;
            using var settings = root.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (settings?.GetValueNames().Any(n => n is "ProxyEnable" or "ProxyServer" or "AutoConfigURL") == true) return false;
        }
        return true;
    }
    public static void Write(ProxyConfiguration value)
    {
        if (!IsEditable()) throw new IOException("The proxy is managed by Windows policy. Editing is not available.");
        var current = Read();
        if (current.Bypass != value.Bypass || current.AutoConfigUrl != value.AutoConfigUrl || (current.Flags & ~3) != (value.Flags & ~3))
            throw new IOException("Automatic proxy or bypass settings changed. Restore those in Windows settings before retrying this undo.");
        int stride = Marshal.SizeOf<Option>();
        IntPtr memory = Marshal.AllocHGlobal(stride * 2), server = Marshal.StringToHGlobalUni(value.Server);
        try
        {
            Marshal.StructureToPtr(new Option { Id = 1, Value = new() { Number = value.Flags } }, memory, false);
            Marshal.StructureToPtr(new Option { Id = 2, Value = new() { Text = server } }, memory + stride, false);
            var list = new OptionList { Size = Marshal.SizeOf<OptionList>(), Count = 2, Options = memory };
            if (!InternetSetOptionW(IntPtr.Zero, 75, ref list, list.Size)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!Notify(IntPtr.Zero, 39, IntPtr.Zero, 0) || !Notify(IntPtr.Zero, 37, IntPtr.Zero, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.FreeHGlobal(server); Marshal.FreeHGlobal(memory); }
    }
}
