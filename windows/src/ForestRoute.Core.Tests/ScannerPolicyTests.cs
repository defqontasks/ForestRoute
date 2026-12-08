using System.Text;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class ScannerPolicyTests
{
    [Theory]
    [InlineData(0xA0000003u)] // Junction / volume mount point
    [InlineData(0xA000000Cu)] // Directory symlink
    [InlineData(0x9000001Au)] // Cloud directory
    [InlineData(0x80001234u)] // Unknown directory provider: conservative leaf
    public void DirectoryReparseRecordsAreNeverDescended(uint tag)
    {
        var entry = new FileEntry("link", FileAttributes.Directory | FileAttributes.ReparsePoint, tag, 50000);
        Assert.Equal(SkipReason.ReparsePoint, ScanPolicy.GetSkipReason(entry, new ScanOptions()));
        Assert.True(ScanPolicy.Classify(entry, 0).HasFlag(NodeFlags.ReparsePoint));
    }

    [Fact]
    public void EveryCloudTagVariantAndLegacyProvidersAreRecognized()
    {
        for (uint variant = 0; variant <= 15; variant++)
            Assert.True(ScanPolicy.IsCloud(0x9000001A | (variant << 12), FileAttributes.ReparsePoint));
        Assert.True(ScanPolicy.IsCloud(0x80000015, FileAttributes.ReparsePoint));
        Assert.True(ScanPolicy.IsCloud(0x80000021, FileAttributes.ReparsePoint));
        Assert.True(ScanPolicy.IsCloud(0, FileAttributes.Offline));
        Assert.True(ScanPolicy.IsCloud(0, (FileAttributes)ScanPolicy.RecallOnDataAccess));
        Assert.False(ScanPolicy.IsCloud(ScanPolicy.MountPointTag, FileAttributes.ReparsePoint));
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(4096, false, true)]
    [InlineData(100000, false, false)]
    public void CloudClassificationUsesResidentSize(long resident, bool onlineOnly, bool partial)
    {
        var entry = new FileEntry("cloud", FileAttributes.ReparsePoint, ScanPolicy.CloudTag, 100000);
        NodeFlags flags = ScanPolicy.Classify(entry, resident);
        Assert.True(flags.HasFlag(NodeFlags.CloudPlaceholder));
        Assert.Equal(onlineOnly, flags.HasFlag(NodeFlags.OnlineOnly));
        Assert.Equal(partial, flags.HasFlag(NodeFlags.Partial));
    }

    [Theory]
    [InlineData("$recycle.bin", SkipReason.SystemDirectory)]
    [InlineData("SYSTEM VOLUME INFORMATION", SkipReason.SystemDirectory)]
    [InlineData("pagefile.sys", SkipReason.SystemFile)]
    [InlineData("HIBERFIL.SYS", SkipReason.SystemFile)]
    [InlineData("swapfile.sys", SkipReason.SystemFile)]
    [InlineData("Windows", SkipReason.None)]
    [InlineData("WinSxS", SkipReason.None)]
    public void DefaultExclusionsDoNotHideWindowsOrWinsxs(string name, SkipReason expected)
    {
        Assert.Equal(expected, ScanPolicy.GetSkipReason(SyntheticFileSystem.Directory(name), new ScanOptions()));
    }

    [Fact]
    public void SystemDirectoryExclusionsCanBeDisabledWithoutEnablingReparseTraversal()
    {
        var options = new ScanOptions { SkipSystemDirectories = false };
        Assert.Equal(SkipReason.None, ScanPolicy.GetSkipReason(SyntheticFileSystem.Directory("$Recycle.Bin"), options));
        Assert.Equal(SkipReason.ReparsePoint, ScanPolicy.GetSkipReason(
            new FileEntry("link", FileAttributes.Directory | FileAttributes.ReparsePoint, ScanPolicy.MountPointTag, 0), options));
    }

    [Theory]
    [InlineData(@"C:\folder", @"\\?\C:\folder")]
    [InlineData(@"\\server\share\folder", @"\\?\UNC\server\share\folder")]
    [InlineData(@"\\?\C:\folder", @"\\?\C:\folder")]
    public void ExtendedPathsSupportLocalAndUncWithoutDuplicatePrefix(string path, string expected) =>
        Assert.Equal(expected, WindowsPath.Extended(path));

    [Theory]
    [InlineData(@"C:\folder\*")]
    [InlineData(@"C:\folder\?")]
    [InlineData(@"\\?\C:\folder\?")]
    [InlineData(@"\\.\PhysicalDrive0")]
    public void ScanRootsCannotContainWildcardsOrDevicePaths(string path)
    {
        if (OperatingSystem.IsWindows()) Assert.Throws<ArgumentException>(() => WindowsPath.Normalize(path));
    }

    [Theory]
    [InlineData(ScanPolicy.MountPointTag, 16)]
    [InlineData(ScanPolicy.SymlinkTag, 20)]
    public void TargetParserReadsBothLinkLayoutsAndRejectsInvalidOffsets(uint tag, int start)
    {
        byte[] target = Encoding.Unicode.GetBytes(@"C:\target");
        byte[] data = new byte[start + target.Length];
        BitConverter.GetBytes(tag).CopyTo(data, 0);
        BitConverter.GetBytes((ushort)target.Length).CopyTo(data, 10);
        target.CopyTo(data, start);
        Assert.Equal(@"C:\target", WindowsScanFileSystem.ParseTarget(data));
        BitConverter.GetBytes(ushort.MaxValue).CopyTo(data, 10);
        Assert.Null(WindowsScanFileSystem.ParseTarget(data));
        Assert.Null(WindowsScanFileSystem.ParseTarget([1, 2, 3]));
    }
}
