using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using ForestRoute.Core.Scanning;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace ForestRoute.Core.Tests;

public class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Requires Windows filesystem APIs.";
    }
}

// Capability checks isolate native link tests. Synthetic policy/dedup tests always run.
public sealed class JunctionFactAttribute : WindowsFactAttribute
{
    public JunctionFactAttribute()
    {
        if (Skip is null) Skip = FixtureCapabilities.JunctionSkip.Value;
    }
}

public sealed class HardLinkFactAttribute : WindowsFactAttribute
{
    public HardLinkFactAttribute()
    {
        if (Skip is null) Skip = FixtureCapabilities.HardLinkSkip.Value;
    }
}

internal static class FixtureCapabilities
{
    internal static readonly Lazy<string?> JunctionSkip = new(() => Probe(junction: true));
    internal static readonly Lazy<string?> HardLinkSkip = new(() => Probe(junction: false));

    private static string? Probe(bool junction)
    {
        using var fixture = new ScanFixture();
        try
        {
            if (junction) fixture.Junction("probe", fixture.Root);
            else fixture.HardLink("probe", fixture.File("source", 8192));
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 1 or 5 or 50 or 1314)
        {
            return $"Native {(junction ? "junction" : "hard-link")} fixture unavailable: {ex.NativeErrorCode} ({ex.Message}). Synthetic coverage remains enabled.";
        }
    }
}

internal sealed class ScanFixture : IDisposable
{
    private readonly List<string> _junctions = [];
    internal string Root { get; }

    internal ScanFixture()
    {
        // Keep test scratch in this project's AI area even when run without the setup script.
        DirectoryInfo? source = new(AppContext.BaseDirectory);
        while (source is not null && !System.IO.File.Exists(Path.Combine(source.FullName, "ForestRoute.sln")))
            source = source.Parent;
        if (source?.Parent is null) throw new InvalidOperationException("Cannot locate the project workspace for test fixtures.");
        string parent = Path.Combine(source.Parent.FullName, "ai_workspace", "P1.2", "fixtures");
        Root = Path.Combine(parent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    internal string DirectoryPath(string relative)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(path);
        return path;
    }

    internal string File(string relative, int length)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] data = new byte[length];
        new Random(42).NextBytes(data); // Nonzero, incompressible data for allocation assertions.
        System.IO.File.WriteAllBytes(path, data);
        return path;
    }

    internal string HardLink(string relative, string target)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!CreateHardLinkW(path, target, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return path;
    }

    internal string SparseFile(string relative, long logicalLength)
    {
        string path = File(relative, 8192);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        if (!SetReparsePoint(stream.SafeFileHandle, 0x000900C4, [], 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        stream.SetLength(logicalLength);
        return path;
    }

    internal string Junction(string relative, string target)
    {
        string path = DirectoryPath(relative);
        byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        byte[] print = Encoding.Unicode.GetBytes(target);
        byte[] buffer = new byte[16 + substitute.Length + 2 + print.Length + 2];
        BitConverter.GetBytes(0xA0000003u).CopyTo(buffer, 0);
        BitConverter.GetBytes((ushort)(buffer.Length - 8)).CopyTo(buffer, 4);
        BitConverter.GetBytes((ushort)substitute.Length).CopyTo(buffer, 10);
        BitConverter.GetBytes((ushort)(substitute.Length + 2)).CopyTo(buffer, 12);
        BitConverter.GetBytes((ushort)print.Length).CopyTo(buffer, 14);
        substitute.CopyTo(buffer, 16);
        print.CopyTo(buffer, 16 + substitute.Length + 2);
        using var handle = CreateFileW(path, 0x40000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        if (!SetReparsePoint(handle, 0x000900A4, buffer, (uint)buffer.Length,
            IntPtr.Zero, 0, out _, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        _junctions.Add(path);
        return path;
    }

    public void Dispose()
    {
        // Remove links themselves before recursive fixture cleanup; never walk targets.
        foreach (string path in _junctions) Directory.Delete(path);
        Directory.Delete(Root, recursive: true);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string file, string existing, IntPtr security);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint sharing,
        IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetReparsePoint(SafeFileHandle handle, uint code, byte[] input,
        uint inputSize, IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);
}

internal sealed class SyntheticFileSystem : IScanFileSystem
{
    internal const string Root = @"C:\fixture";
    internal Dictionary<string, FileEntry[]> Directories { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, FileMetadata> Metadata { get; } = new(StringComparer.Ordinal);
    internal Func<string, CancellationToken, IEnumerable<FileEntry>>? EnumerateOverride { get; init; }
    internal Func<string, FileEntry, FileMetadata>? MetadataOverride { get; init; }
    internal Func<string, FileEntry>? RootOverride { get; init; }

    public FileEntry ReadEntry(string path) => RootOverride?.Invoke(path) ?? Directory("fixture");
    public IEnumerable<FileEntry> Enumerate(string directory, CancellationToken token) =>
        EnumerateOverride?.Invoke(directory, token) ?? Directories.GetValueOrDefault(directory, []);
    public FileMetadata ReadMetadata(string path, FileEntry entry) =>
        MetadataOverride?.Invoke(path, entry) ?? Metadata.GetValueOrDefault(path, new FileMetadata(0));

    internal static FileEntry Directory(string name) => new(name, FileAttributes.Directory, 0, 0);
    internal static FileEntry File(string name, long size = 100) => new(name, FileAttributes.Normal, 0, size);
}

internal static class ScanResults
{
    internal static async Task<(ScanSnapshot Totals, List<ScanUpdate> Updates, Dictionary<long, ScanNode> Nodes)>
        Read(ScanSession session)
    {
        List<ScanUpdate> updates = [];
        Dictionary<long, ScanNode> nodes = [];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await foreach (ScanUpdate update in session.ReadUpdatesAsync(timeout.Token))
            {
                updates.Add(update);
                if (update.Node is { } node) nodes[node.Id] = node;
            }
        }
        catch { session.Cancel(); throw; }
        ScanSnapshot totals = await session.Completion.WaitAsync(timeout.Token);
        Assert.Equal(totals, session.Snapshot);
        Assert.Single(updates, update => update.Kind == ScanUpdateKind.Completed);
        Assert.Equal(ScanUpdateKind.Completed, updates[^1].Kind);
        Assert.Equal(totals, updates[^1].Snapshot);
        Assert.Equal(Enumerable.Range(1, updates.Count).Select(value => (long)value), updates.Select(update => update.Sequence));
        return (totals, updates, nodes);
    }
}
