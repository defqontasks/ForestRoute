using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

[SupportedOSPlatform("windows")]
public sealed class NativeScannerTests
{
    [WindowsFact]
    public async Task EnumerationTimestampsReachScanNodesWithoutChangingTotals()
    {
        using var fixture = new ScanFixture();
        string file = fixture.File(@"dated\file.bin", 1234);
        var timestamp = new DateTime(2025, 8, 7, 12, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, timestamp);
        File.SetLastAccessTimeUtc(file, timestamp.AddDays(-2));
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(file)!, timestamp.AddDays(-1));
        await using var scan = new DirectoryScanner().StartScan(fixture.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(new DateTimeOffset(timestamp), result.Nodes.Values.Single(node => node.Name == "file.bin").LastModifiedUtc);
        Assert.Equal(new DateTimeOffset(timestamp.AddDays(-2)), result.Nodes.Values.Single(node => node.Name == "file.bin").LastAccessUtc);
        Assert.Equal(new DateTimeOffset(timestamp.AddDays(-1)), result.Nodes.Values.Single(node => node.Name == "dated").LastModifiedUtc);
        Assert.Equal(1234, result.Totals.LogicalBytes);
        Assert.Equal(0, result.Totals.Errors);
    }

    [WindowsFact]
    public async Task NestedFixtureReportsExactLogicalTotalsAndLiveProgress()
    {
        using var fixture = new ScanFixture();
        fixture.File("one.bin", 8193);
        fixture.File(@"nested\two.bin", 17001);
        fixture.File(@"nested\deep\three.bin", 21013);
        fixture.DirectoryPath("empty");
        await using var scan = new DirectoryScanner().StartScan(fixture.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(ScanState.Completed, result.Totals.State);
        Assert.Equal(46207, result.Totals.LogicalBytes);
        Assert.Equal(result.Totals.LogicalBytes, result.Totals.NamedLogicalBytes);
        Assert.Equal(3, result.Totals.Files);
        Assert.Equal(4, result.Totals.Directories);
        Assert.Equal(7, result.Totals.Nodes);
        Assert.Equal(0, result.Totals.Errors);
        Assert.Equal(0, result.Totals.UnknownSizes);
        Assert.Equal(0, result.Totals.UnknownIdentities);
        Assert.True(result.Totals.AllocatedBytes >= result.Totals.LogicalBytes);
        Assert.Equal(result.Totals.AllocatedBytes, result.Nodes.Values.Sum(node => node.AllocatedSize));
        Assert.Contains(result.Updates, update => update.Snapshot.State == ScanState.Running && update.Snapshot.Files > 0);
        Assert.DoesNotContain(result.Nodes.Values, node => node.Name is "." or "..");
        foreach (ScanNode node in result.Nodes.Values.Where(node => node.ParentId.HasValue))
            Assert.True(node.ParentId < node.Id);
    }

    [JunctionFact]
    public async Task JunctionLoopAndSecondNameAreVisibleLeavesAndDoNotDoubleCount()
    {
        using var fixture = new ScanFixture();
        fixture.File(@"data\payload.bin", 16001);
        fixture.Junction(@"data\loop", fixture.Root);
        fixture.Junction("second-name", Path.Combine(fixture.Root, "data"));
        await using var scan = new DirectoryScanner().StartScan(fixture.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(ScanState.Completed, result.Totals.State);
        Assert.Equal(16001, result.Totals.LogicalBytes);
        Assert.Equal(1, result.Totals.Files);
        Assert.Equal(5, result.Totals.Nodes);
        Assert.Equal(0, result.Totals.Errors);
        var links = result.Nodes.Values.Where(node => node.IsReparsePoint).ToArray();
        Assert.Equal(2, links.Length);
        foreach (ScanNode link in links)
        {
            Assert.Equal(SkipReason.ReparsePoint, link.SkipReason);
            Assert.Equal(0, link.AllocatedSize);
            Assert.False(string.IsNullOrEmpty(link.ReparseTarget));
            Assert.DoesNotContain(result.Nodes.Values, node => node.ParentId == link.Id);
        }
        Assert.Equal(result.Nodes.Values.Single(node => !node.IsDirectory).AllocatedSize, result.Totals.AllocatedBytes);

        // Selecting a junction as the root must not quietly follow it either.
        await using var rootLink = new DirectoryScanner().StartScan(Path.Combine(fixture.Root, "second-name"));
        var linkedResult = await ScanResults.Read(rootLink);
        Assert.Equal(1, linkedResult.Totals.Nodes);
        Assert.Equal(0, linkedResult.Totals.AllocatedBytes);
        Assert.Equal(SkipReason.ReparsePoint, linkedResult.Nodes.Values.Single().SkipReason);
    }

    [HardLinkFact]
    public async Task RealHardLinksAcrossDirectoriesHaveOneAllocationRegardlessOfWorkerWinner()
    {
        using var fixture = new ScanFixture();
        string source = fixture.File(@"a\source.bin", 32769);
        fixture.HardLink(@"b\alias.bin", source);
        fixture.HardLink(@"c\alias.bin", source);
        foreach (int workers in new[] { 1, 4, 8 })
        {
            await using var scan = new DirectoryScanner().StartScan(fixture.Root, new ScanOptions { WorkerCount = workers });
            var result = await ScanResults.Read(scan);
            Assert.Equal(32769, result.Totals.LogicalBytes);
            Assert.Equal(32769 * 3, result.Totals.NamedLogicalBytes);
            Assert.Equal(2, result.Totals.DuplicateHardLinks);
            Assert.Equal(0, result.Totals.Errors);
            var files = result.Nodes.Values.Where(node => !node.IsDirectory).ToArray();
            Assert.All(files, node => Assert.True(node.Flags.HasFlag(NodeFlags.HardLink)));
            Assert.Single(files.Select(node => node.Identity).Distinct());
            var first = Assert.Single(files, node => node.HardLinkToNodeId is null);
            Assert.True(first.AllocatedSize >= 32769);
            Assert.Equal(first.AllocatedSize, result.Totals.AllocatedBytes);
            foreach (ScanNode alias in files.Where(node => node.HardLinkToNodeId.HasValue))
            {
                Assert.Equal(first.Id, alias.HardLinkToNodeId);
                Assert.Equal(0, alias.AllocatedSize);
                Assert.Equal(0, alias.CountedLogicalSize);
            }
        }
    }

    [WindowsFact]
    public async Task LongUnicodePathsAndExtendedRootWork()
    {
        using var fixture = new ScanFixture();
        string relative = string.Join('\\', Enumerable.Repeat(new string('a', 65), 5)) + @"\森-route.bin";
        fixture.File(relative, 12000);
        await using var scan = new DirectoryScanner().StartScan(@"\\?\" + fixture.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(12000, result.Totals.LogicalBytes);
        Assert.Equal(0, result.Totals.Errors);
        Assert.Contains(result.Nodes.Values, node => node.Name == "森-route.bin" && node.Path.Length > 260);
    }

    [WindowsFact]
    public async Task DefaultExclusionsRemainVisibleButAreNotDescended()
    {
        using var fixture = new ScanFixture();
        fixture.File(@"$Recycle.Bin\hidden.bin", 10000);
        fixture.File(@"System Volume Information\hidden.bin", 10000);
        fixture.File("visible.bin", 9000);
        fixture.File("pagefile.sys", 5000);
        await using var scan = new DirectoryScanner().StartScan(fixture.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(14000, result.Totals.LogicalBytes);
        Assert.Equal(5, result.Totals.Nodes);
        Assert.Equal(3, result.Nodes.Values.Count(node => node.Flags.HasFlag(NodeFlags.Excluded)));
        Assert.Equal(0, result.Totals.Errors);
    }

    [WindowsFact]
    public async Task DeniedDirectoryGetsPermissionBadgeAndSiblingStillScans()
    {
        using var fixture = new ScanFixture();
        string denied = fixture.DirectoryPath("denied");
        fixture.File(@"denied\hidden.bin", 9000);
        fixture.File("visible.bin", 7000);
        var directory = new DirectoryInfo(denied);
        byte[] original = directory.GetAccessControl().GetSecurityDescriptorBinaryForm();
        DirectorySecurity restricted = directory.GetAccessControl();
        using WindowsIdentity current = WindowsIdentity.GetCurrent();
        restricted.AddAccessRule(new FileSystemAccessRule(current.User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
        try
        {
            directory.SetAccessControl(restricted);
            await using var scan = new DirectoryScanner().StartScan(fixture.Root);
            var result = await ScanResults.Read(scan);
            Assert.Equal(ScanState.Completed, result.Totals.State);
            Assert.Equal(7000, result.Totals.LogicalBytes);
            Assert.Equal(1, result.Totals.Errors);
            ScanNode node = Assert.Single(result.Nodes.Values, node => node.Name == "denied");
            Assert.True(node.Flags.HasFlag(NodeFlags.PermissionDenied));
            Assert.Equal(SkipReason.Unreadable, node.SkipReason);
            Assert.Equal(5, node.Error!.NativeErrorCode);
        }
        finally
        {
            // Mark the access section dirty; reapplying an unmodified DirectorySecurity
            // instance is a no-op and would leave the fixture's deny ACE in place.
            var restored = new DirectorySecurity();
            restored.SetSecurityDescriptorBinaryForm(original, AccessControlSections.Access);
            directory.SetAccessControl(restored);
        }
    }

    [WindowsFact]
    public async Task SparseFileCountsResidentAllocationInsteadOfLogicalExtent()
    {
        using var fixture = new ScanFixture();
        const long logical = 32 * 1024 * 1024;
        fixture.SparseFile("sparse.bin", logical);
        await using var scan = new DirectoryScanner().StartScan(fixture.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(logical, result.Totals.LogicalBytes);
        Assert.InRange(result.Totals.AllocatedBytes, 8192, logical / 2);
        Assert.Equal(0, result.Totals.Errors);
        Assert.Equal(0, result.Totals.UnknownSizes);
    }

    [WindowsFact]
    public async Task MissingRootCompletesWithAnErrorNode()
    {
        using var fixture = new ScanFixture();
        await using var scan = new DirectoryScanner().StartScan(Path.Combine(fixture.Root, "missing"));
        var result = await ScanResults.Read(scan);
        Assert.Equal(ScanState.Completed, result.Totals.State);
        Assert.Equal(1, result.Totals.Errors);
        Assert.Equal(1, result.Totals.Nodes);
        Assert.Equal(SkipReason.Unreadable, result.Nodes.Values.Single().SkipReason);
    }

    [WindowsFact]
    public void NativeStructLayoutsMatchWindowsAbi()
    {
        Assert.Equal(592, Marshal.SizeOf<NativeMethods.FindData>());
        Assert.Equal(24, Marshal.SizeOf<NativeMethods.StandardInfo>());
        Assert.Equal(24, Marshal.SizeOf<NativeMethods.IdInfo>());
        Assert.Equal(16, Marshal.SizeOf<NativeMethods.CompressionInfo>());
        Assert.Equal(52, Marshal.SizeOf<NativeMethods.ByHandleInfo>());
        Assert.Equal(20, Marshal.OffsetOf<NativeMethods.StandardInfo>("DeletePending").ToInt32());
    }
}
