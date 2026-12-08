namespace ForestRoute.Core.Scanning;

internal static class ScanPolicy
{
    internal const uint MountPointTag = 0xA0000003;
    internal const uint SymlinkTag = 0xA000000C;
    internal const uint CloudTag = 0x9000001A;
    internal const uint RecallOnOpen = 0x00040000;
    internal const uint RecallOnDataAccess = 0x00400000;

    internal static bool IsNotLocal(FileAttributes attributes) =>
        ((uint)attributes & (RecallOnOpen | RecallOnDataAccess | (uint)FileAttributes.Offline)) != 0;

    internal static bool IsCloud(uint tag, FileAttributes attributes) =>
        (tag & 0xFFFF0FFF) == CloudTag ||
        tag is 0x80000015 or 0x80000021 || // FILE_PLACEHOLDER / ONEDRIVE (legacy providers)
        IsNotLocal(attributes);

    internal static bool IsNameSurrogate(uint tag) => (tag & 0x20000000) != 0;

    internal static NodeFlags Classify(FileEntry entry, long? localBytes)
    {
        NodeFlags flags = NodeFlags.None;
        if (entry.IsDirectory) flags |= NodeFlags.Directory;
        if (entry.IsReparse) flags |= NodeFlags.ReparsePoint;
        if (IsCloud(entry.ReparseTag, entry.Attributes))
        {
            flags |= NodeFlags.CloudPlaceholder;
            if (IsNotLocal(entry.Attributes) || (localBytes == 0 && entry.LogicalSize > 0)) flags |= NodeFlags.OnlineOnly;
            else if (localBytes.HasValue && localBytes < entry.LogicalSize) flags |= NodeFlags.Partial;
        }
        return flags;
    }

    internal static SkipReason GetSkipReason(FileEntry entry, ScanOptions options)
    {
        // Conservative: even unrecognized directory reparse points are visible leaves.
        // This also avoids causing a cloud provider to populate placeholder directories.
        if (entry.IsReparse && (entry.IsDirectory || IsNameSurrogate(entry.ReparseTag)))
            return SkipReason.ReparsePoint;
        if (entry.IsDirectory && IsNotLocal(entry.Attributes)) return SkipReason.NotLocal;
        if (options.SkipSystemDirectories && entry.IsDirectory &&
            (entry.Name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
             entry.Name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)))
            return SkipReason.SystemDirectory;
        if (options.SkipSystemDirectories && (entry.Name.Equals("pagefile.sys", StringComparison.OrdinalIgnoreCase) ||
            entry.Name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase) ||
            entry.Name.Equals("swapfile.sys", StringComparison.OrdinalIgnoreCase)))
            return SkipReason.SystemFile;
        return SkipReason.None;
    }
}

internal sealed record FileEntry(string Name, FileAttributes Attributes, uint ReparseTag, long LogicalSize)
{
    public DateTimeOffset? LastModifiedUtc { get; init; }
    public DateTimeOffset? LastAccessUtc { get; init; }
    public DateTimeOffset? CreatedUtc { get; init; }
    internal bool IsDirectory => Attributes.HasFlag(FileAttributes.Directory);
    internal bool IsReparse => Attributes.HasFlag(FileAttributes.ReparsePoint);
}

internal sealed record FileMetadata(long? AllocatedSize, FileIdentity? Identity = null,
    uint LinkCount = 1, string? ReparseTarget = null, ScanError? Error = null, long? LogicalSize = null,
    FileAttributes? Attributes = null);

internal interface IScanFileSystem
{
    FileEntry ReadEntry(string path);
    IEnumerable<FileEntry> Enumerate(string directory, CancellationToken cancellationToken);
    FileMetadata ReadMetadata(string path, FileEntry entry);
}
