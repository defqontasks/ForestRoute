using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class PlaceholderSafetyTests
{
    public static IEnumerable<object[]> PlaceholderAttributes()
    {
        uint[] flags = [ScanPolicy.RecallOnOpen, ScanPolicy.RecallOnDataAccess, (uint)FileAttributes.Offline];
        for (int mask = 1; mask < 8; mask++)
        {
            uint attributes = 0;
            for (int i = 0; i < flags.Length; i++) if ((mask & (1 << i)) != 0) attributes |= flags[i];
            yield return [(FileAttributes)attributes];
        }
    }

    [Theory]
    [MemberData(nameof(PlaceholderAttributes))]
    public async Task EveryRecallAttributeIsNotLocalEvenInsideAnIncludedCloudFolder(FileAttributes attributes)
    {
        var fs = new SyntheticFileSystem();
        string cloud = Path.Combine(SyntheticFileSystem.Root, "OneDrive");
        fs.Directories[SyntheticFileSystem.Root] = [SyntheticFileSystem.Directory("OneDrive")];
        fs.Directories[cloud] =
        [
            new("online", attributes, 0, 1000000),
            new("tagged", attributes | FileAttributes.ReparsePoint, ScanPolicy.CloudTag, 2000000),
            new("directory", attributes | FileAttributes.Directory, 0, 0),
            SyntheticFileSystem.File("local", 100),
        ];
        fs.Directories[Path.Combine(cloud, "directory")] = [SyntheticFileSystem.File("must-not-enumerate", 999999)];
        // Even a provider returning a stale, nonzero allocation must not inflate local usage.
        fs.Metadata[Path.Combine(cloud, "online")] = new(1000000, new(1, 1, 0));
        fs.Metadata[Path.Combine(cloud, "tagged")] = new(2000000, new(1, 2, 0));
        fs.Metadata[Path.Combine(cloud, "local")] = new(4096, new(1, 3, 0));
        await using var scan = new DirectoryScanner(fs).StartScan(SyntheticFileSystem.Root,
            new() { Exclusions = CloudStorageExclusions.SetAll(false).GetRules(SyntheticFileSystem.Root, _ => null) });
        var result = await ScanResults.Read(scan);
        Assert.Equal(ScanState.Completed, result.Totals.State);
        Assert.Equal(4096, result.Totals.AllocatedBytes);
        Assert.Equal(3000100, result.Totals.LogicalBytes);
        Assert.Equal(0, result.Totals.UnknownSizes);
        Assert.Equal(0, result.Totals.UnknownIdentities);
        Assert.DoesNotContain(result.Nodes.Values, node => node.Name == "must-not-enumerate");
        foreach (string name in new[] { "online", "tagged", "directory" })
        {
            var node = Assert.Single(result.Nodes.Values, node => node.Name == name);
            Assert.Equal(0, node.AllocatedSize);
            Assert.True(node.Flags.HasFlag(NodeFlags.OnlineOnly));
            Assert.True(node.Flags.HasFlag(NodeFlags.CloudPlaceholder));
            Assert.False(node.Flags.HasFlag(NodeFlags.Partial));
        }
        Assert.Equal(SkipReason.NotLocal, Assert.Single(result.Nodes.Values, node => node.Name == "directory").SkipReason);
    }

    [Theory]
    [MemberData(nameof(PlaceholderAttributes))]
    public void NativeMetadataShortCircuitsBeforeAnyOpenForFilesAndDirectories(FileAttributes attributes)
    {
        var fs = new WindowsScanFileSystem();
        // Invalid paths would throw if any native open or provider call were attempted.
        foreach (FileAttributes kind in new[] { (FileAttributes)0, FileAttributes.Directory, FileAttributes.ReparsePoint })
        {
            var metadata = fs.ReadMetadata("\0must-not-open", new("online", attributes | kind, 0, 5000000));
            Assert.Equal(0, metadata.AllocatedSize);
            Assert.Null(metadata.Error);
        }
    }

    [WindowsFact]
    public async Task AttributesRefreshedDuringMetadataReadAlsoPreventAllocationAndTraversal()
    {
        var fs = new SyntheticFileSystem
        {
            MetadataOverride = (_, entry) => entry.Name == "changed"
                ? new(100000, Attributes: FileAttributes.Directory | FileAttributes.Offline)
                : new(0),
        };
        fs.Directories[SyntheticFileSystem.Root] = [SyntheticFileSystem.Directory("changed")];
        fs.Directories[Path.Combine(SyntheticFileSystem.Root, "changed")] = [SyntheticFileSystem.File("must-not-enumerate")];
        await using var scan = new DirectoryScanner(fs).StartScan(SyntheticFileSystem.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(2, result.Totals.Nodes);
        Assert.Equal(0, result.Totals.AllocatedBytes);
        Assert.Equal(SkipReason.NotLocal, Assert.Single(result.Nodes.Values, node => node.Name == "changed").SkipReason);
    }
}
