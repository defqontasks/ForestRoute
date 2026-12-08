using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ForestRoute.Core.Duplicates;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Privacy;

[SupportedOSPlatform("windows")]
public sealed class WindowsPrivacyBackend : IPrivacyBackend
{
    public Task<PrivacySnapshot> PreviewAsync(CancellationToken token) => Task.Run(() =>
        new WindowsPrivacyPreview().Capture(DefaultLocations(), QueryRecycleBin(), token), token);

    internal static IReadOnlyList<PrivacyBrowserLocation> DefaultLocations()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programs86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        bool Installed(string relative) => new[] { local, programs, programs86 }
            .Where(Path.IsPathFullyQualified).Any(root => LocalExecutableExists(Path.Combine(root, relative)));
        string Under(string root, string relative) => Path.IsPathFullyQualified(root) ? Path.Combine(root, relative)
            : throw new IOException("Windows could not locate the current user's profile folders.");
        return [
            new("edge", "Microsoft Edge", Under(local, @"Microsoft\Edge\User Data"), null, Installed(@"Microsoft\Edge\Application\msedge.exe")),
            new("chrome", "Google Chrome", Under(local, @"Google\Chrome\User Data"), null, Installed(@"Google\Chrome\Application\chrome.exe")),
            new("firefox", "Firefox", Under(roaming, @"Mozilla\Firefox\Profiles"), Under(local, @"Mozilla\Firefox\Profiles"), Installed(@"Mozilla Firefox\firefox.exe"))
        ];
    }

    private static bool LocalExecutableExists(string path)
    {
        try
        {
            using var guard = PrivacyDirectoryGuard.Open(Path.GetDirectoryName(path)!);
            var entry = new WindowsScanFileSystem().ReadEntry(path);
            return !entry.IsDirectory && entry.ReparseTag == 0 && (entry.Attributes & PrivacyDirectoryGuard.UnsafeAttributes) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
    }

    public async Task RecycleAsync(BrowserPrivacyRow row, ScanNode file, nint owner, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!row.CanClean || !row.Files.Contains(file)) throw new InvalidOperationException("This file is not an eligible preview selection.");
        string processName = row.BrowserId switch { "edge" => "msedge", "chrome" => "chrome", "firefox" => "firefox", _ => throw new InvalidOperationException("Unsupported browser.") };
        var processes = Process.GetProcessesByName(processName);
        try { if (processes.Length > 0) throw new IOException($"Close {row.Browser}, including its background processes, then refresh and try again."); }
        finally { foreach (var process in processes) process.Dispose(); }
        // Protect all history database sidecars together. If any are busy/changed, do not start this operation.
        var held = new List<IDisposable>();
        try
        {
            held.Add(PrivacyDirectoryGuard.Open(Path.GetDirectoryName(file.Path)!));
            if (row.Kind == PrivacyDataKind.History)
                foreach (var sibling in row.Files.Where(candidate => Path.GetDirectoryName(candidate.Path) == Path.GetDirectoryName(file.Path)))
                {
                    // Previously recycled siblings are absent. Remaining files still have to match the preview.
                    try { held.Add(GuardedScanFile.Open(sibling, shareDelete: true)); }
                    catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is 2 or 3) { }
                }
            token.ThrowIfCancellationRequested();
            await WindowsRecycleBin.RecycleAsync(file, owner).ConfigureAwait(false);
        }
        finally { for (int i = held.Count - 1; i >= 0; i--) held[i].Dispose(); }
    }

    public Task ClearRecentItemsAsync(CancellationToken token) => ShellAsync(() =>
    {
        token.ThrowIfCancellationRequested();
        // Documented Shell API: NULL clears the current user's recent documents and automatic Jump List history.
        // https://learn.microsoft.com/windows/win32/api/shlobj_core/nf-shlobj_core-shaddtorecentdocs
        SHAddToRecentDocs(0, IntPtr.Zero);
    });

    public Task EmptyRecycleBinAsync(nint owner, CancellationToken token) => ShellAsync(() =>
    {
        token.ThrowIfCancellationRequested();
        // Called only after BOTH application confirmations. No Shell confirmation is auto-answered.
        // https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shemptyrecyclebinw
        int result = SHEmptyRecycleBinW(owner, null, 0x1 | 0x2 | 0x4); // NOCONFIRMATION, NOPROGRESSUI, NOSOUND
        Marshal.ThrowExceptionForHR(result);
    });

    private static Task ShellAsync(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { try { action(); completion.SetResult(); } catch (Exception ex) { completion.SetException(ex); } })
            { IsBackground = true, Name = "ForestRoute Privacy Shell" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return completion.Task;
    }
    private static RecycleBinPreview QueryRecycleBin()
    {
        var info = new RecycleBinInfo { Size = (uint)Marshal.SizeOf<RecycleBinInfo>() };
        int result = SHQueryRecycleBinW(null, ref info);
        return result >= 0 && info.Bytes >= 0 && info.Items >= 0 ? new(info.Bytes, info.Items)
            : new(null, null, $"Recycle Bin size unavailable (0x{result:X8}).");
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct RecycleBinInfo { public uint Size; public long Bytes; public long Items; }
    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? root, ref RecycleBinInfo info);
    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(nint owner, string? root, uint flags);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void SHAddToRecentDocs(uint flags, nint data);
}
