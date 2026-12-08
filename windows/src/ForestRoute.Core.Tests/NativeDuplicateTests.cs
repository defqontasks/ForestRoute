using System.Runtime.Versioning;
using System.Security.Cryptography;
using ForestRoute.Core.Duplicates;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

[SupportedOSPlatform("windows")]
public sealed class NativeDuplicateTests
{
    private static async Task<DuplicateScanSnapshot> Scan(string root)
    {
        await using var session = new DirectoryScanner().StartScan(root);
        var result = await ScanResults.Read(session);
        Assert.Equal(0, result.Totals.Errors);
        return new(1, root, ExplorerState.Completed, result.Nodes.Values.ToArray());
    }

    [HardLinkFact]
    public async Task RealCopiesMatchWhileHardLinksShareOneRepresentativeAndUniqueSizesAreSkipped()
    {
        using var fixture = new ScanFixture();
        string original = fixture.File(@"original\source.bin", 16385);
        string copy = Path.Combine(fixture.DirectoryPath("copies"), "copy.bin");
        File.Copy(original, copy);
        fixture.HardLink(@"aliases\linked.bin", original);
        string different = fixture.File("different.bin", 16385);
        File.WriteAllBytes(different, new byte[16385]);
        fixture.File("unique.bin", 16386);
        var snapshot = await Scan(fixture.Root);
        var result = await new DuplicateFinder().FindAsync(snapshot);
        var group = Assert.Single(result.Copies);
        Assert.Equal(2, group.Files.Count);
        Assert.Equal(2, group.Files.Select(f => f.Node.Identity).Distinct().Count());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original))), group.Hash);
        Assert.Equal(2, Assert.Single(result.HardLinks).Files.Count);
        Assert.Equal(3, result.HashedFiles);
        Assert.Equal(0, result.SkippedFiles);
        Assert.Empty(result.Issues);
    }

    [JunctionFact]
    public async Task JunctionTargetsAreNotScannedOrCompared()
    {
        using var fixture = new ScanFixture();
        using var outside = new ScanFixture();
        fixture.File("local.bin", 4096);
        outside.File("outside.bin", 4096);
        fixture.Junction("junction", outside.Root);
        var snapshot = await Scan(fixture.Root);
        Assert.DoesNotContain(snapshot.Nodes, n => n.Name == "outside.bin");
        var result = await new DuplicateFinder().FindAsync(snapshot);
        Assert.Empty(result.Copies);
        Assert.Equal(0, result.HashedFiles);
    }

    [JunctionFact]
    public async Task ParentReplacedByJunctionAfterScanIsRejectedBeforeReadingOrRecycling()
    {
        using var fixture = new ScanFixture();
        fixture.File(@"branch\first.bin", 4096);
        fixture.File("second.bin", 4096);
        var snapshot = await Scan(fixture.Root);
        string original = Path.Combine(fixture.Root, "branch");
        string moved = Path.Combine(fixture.Root, "moved");
        Assert.StartsWith(fixture.Root + Path.DirectorySeparatorChar, Path.GetFullPath(original));
        Assert.StartsWith(fixture.Root + Path.DirectorySeparatorChar, Path.GetFullPath(moved));
        Directory.Move(original, moved);
        fixture.Junction("branch", moved);
        var result = await new DuplicateFinder().FindAsync(snapshot);
        Assert.Empty(result.Copies);
        Assert.Equal(1, result.HashedFiles);
        Assert.Contains("junction", Assert.Single(result.Issues).Message);
        var node = snapshot.Nodes.Single(n => n.Name == "first.bin");
        await Assert.ThrowsAsync<IOException>(() => WindowsRecycleBin.RecycleAsync(node, IntPtr.Zero));
        Assert.True(File.Exists(Path.Combine(moved, "first.bin")));
    }

    [WindowsFact]
    public async Task ChangedLengthTimestampAndIdentityAreRejected()
    {
        using var fixture = new ScanFixture();
        string path = fixture.File("source.bin", 4096);
        var snapshot = await Scan(fixture.Root);
        var node = snapshot.Nodes.Single(n => n.Name == "source.bin");
        var reader = new WindowsDuplicateContentReader();
        Assert.Throws<IOException>(() => reader.Hash(node with { LogicalSize = 4095 }, default));
        Assert.Throws<IOException>(() => reader.Hash(node with { LastModifiedUtc = node.LastModifiedUtc!.Value.AddMinutes(-1) }, default));
        Assert.Throws<IOException>(() => reader.Hash(node with { Identity = new(0, 0, 0) }, default));
        File.AppendAllText(path, "changed");
        await Assert.ThrowsAsync<IOException>(() => WindowsRecycleBin.RecycleAsync(node, IntPtr.Zero));
        Assert.True(File.Exists(path));
    }

    [WindowsFact]
    public async Task EmptyCopiesMatchWithoutDependingOnTheScannersCountedSize()
    {
        using var fixture = new ScanFixture();
        fixture.File("empty-a.bin", 0);
        fixture.File("empty-b.bin", 0);
        fixture.File("unique.bin", 1);
        var result = await new DuplicateFinder().FindAsync(await Scan(fixture.Root));
        var group = Assert.Single(result.Copies);
        Assert.Equal(0, group.Size);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Array.Empty<byte>())), group.Hash);
        Assert.Equal(2, result.HashedFiles);
        Assert.Empty(result.Issues);
    }

    [WindowsFact]
    public async Task HashingReleasesHandlesAndRejectsAnActiveWriter()
    {
        using var fixture = new ScanFixture();
        string path = fixture.File("source.bin", 4096);
        var node = (await Scan(fixture.Root)).Nodes.Single(n => n.Name == "source.bin");
        var reader = new WindowsDuplicateContentReader();
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            Assert.Throws<System.ComponentModel.Win32Exception>(() => reader.Hash(node, default));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), reader.Hash(node, default));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => reader.Hash(node, cancellation.Token));
        // Success, failed opens and cancellation must all release their leaf/ancestor handles.
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(4096, exclusive.Length);
    }

    [WindowsFact]
    public async Task LongUnicodePathsCanBeHashed()
    {
        using var fixture = new ScanFixture();
        string directory = string.Join('\\', Enumerable.Repeat(new string('a', 60), 4));
        fixture.File(directory + @"\森.bin", 4096);
        fixture.File("copy.bin", 4096);
        var result = await new DuplicateFinder().FindAsync(await Scan(fixture.Root));
        Assert.Equal(2, Assert.Single(result.Copies).Files.Count);
        Assert.Empty(result.Issues);
    }

    [HardLinkFact]
    public async Task ShellRecyclesOnlyTheSelectedNameAndKeepsItsCopyAndHardLink()
    {
        using var fixture = new ScanFixture();
        string source = fixture.File("source.bin", 4096);
        string alias = fixture.HardLink("alias.bin", source);
        string copy = fixture.File("copy.bin", 4096);
        byte[] expected = File.ReadAllBytes(source);
        var snapshot = await Scan(fixture.Root);
        var node = snapshot.Nodes.Single(n => n.Name == "alias.bin");
        await WindowsRecycleBin.RecycleAsync(node, IntPtr.Zero).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(File.Exists(alias));
        Assert.Equal(expected, File.ReadAllBytes(source));
        Assert.Equal(expected, File.ReadAllBytes(copy));
        var result = await new DuplicateFinder().FindAsync(await Scan(fixture.Root));
        Assert.Equal(2, Assert.Single(result.Copies).Files.Count);
    }

    [WindowsFact]
    public void RecycleSinkVetoesPermanentDeleteAndRequiresARecycleBinItemForSuccess()
    {
        int validations = 0;
        var sink = new WindowsRecycleBin.RecycleSink(() => validations++);
        Assert.True(sink.PreDeleteItem(0, IntPtr.Zero) < 0);
        Assert.Equal(0, validations);
        Assert.Equal(0, sink.PreDeleteItem(0x80, IntPtr.Zero));
        Assert.Equal(1, validations);
        sink.PostDeleteItem(0x80, IntPtr.Zero, 0, IntPtr.Zero);
        Assert.False(sink.Recycled);
        sink.PostDeleteItem(0x80, IntPtr.Zero, unchecked((int)0x80004005), new IntPtr(1));
        Assert.False(sink.Recycled);
        sink.PostDeleteItem(0x80, IntPtr.Zero, 0, new IntPtr(1));
        Assert.True(sink.Recycled);
        var stale = new WindowsRecycleBin.RecycleSink(() => throw new IOException("changed"));
        Assert.True(stale.PreDeleteItem(0x80, IntPtr.Zero) < 0);
    }
}
