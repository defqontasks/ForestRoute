namespace ForestRoute.Core.Scanning;

public sealed record ScanOptions
{
    public int WorkerCount { get; init; } = 4;
    public bool SkipSystemDirectories { get; init; } = true;
    public IReadOnlyList<string> Exclusions { get; init; } = [];
    public bool ForceFullRescan { get; init; }
}

[Flags]
public enum NodeFlags
{
    None = 0,
    Directory = 1,
    ReparsePoint = 2,
    HardLink = 4,
    DuplicateHardLink = 8,
    CloudPlaceholder = 16,
    OnlineOnly = 32,
    Partial = 64,
    Excluded = 128,
    Error = 256,
    PermissionDenied = 512,
    SizeUnknown = 1024,
    IdentityUnknown = 2048,
}

public enum ScanState { Running, Completed, Cancelled, Failed }
public enum ScanUpdateKind { Node, Error, Completed }
public enum SkipReason { None, ReparsePoint, SystemDirectory, SystemFile, Unreadable, NotLocal }

/// <summary>Volume serial plus the full 128-bit file ID (64-bit fallback on older file systems).</summary>
public readonly record struct FileIdentity(ulong VolumeSerial, ulong Low, ulong High);

public sealed record ScanError(string Path, string Operation, int? NativeErrorCode, string Message)
{
    public bool IsPermissionDenied => NativeErrorCode == 5;
}

/// <summary>
/// Immutable node; an Error update replaces the earlier node with the same ID.
/// LogicalSize is the name's length. CountedLogicalSize and AllocatedSize are zero for
/// duplicate hard links. A null AllocatedSize means unknown, never an estimate of zero.
/// Directories and name-surrogate reparse points contribute no file data.
/// Recall/offline entries retain their named logical length but contribute zero local allocation.
/// </summary>
public sealed record ScanNode(
    long Id, long? ParentId, string Path, string Name, NodeFlags Flags,
    uint ReparseTag, string? ReparseTarget, FileIdentity? Identity,
    long LogicalSize, long CountedLogicalSize, long? AllocatedSize,
    long? HardLinkToNodeId, SkipReason SkipReason, ScanError? Error)
{
    public DateTimeOffset? LastModifiedUtc { get; init; }
    public DateTimeOffset? LastAccessUtc { get; init; }
    public DateTimeOffset? CreatedUtc { get; init; }
    public FileAttributes Attributes { get; init; }
    public bool IsDirectory => Flags.HasFlag(NodeFlags.Directory);
    public bool IsReparsePoint => Flags.HasFlag(NodeFlags.ReparsePoint);
}

/// <summary>
/// LogicalBytes and AllocatedBytes count each known file identity once.
/// NamedLogicalBytes includes every file name, including hard-link aliases.
/// Unknown sizes are omitted; unknown identities can prevent deduplication. These
/// counters and Errors indicate incomplete totals. Directory metadata,
/// alternate data streams and file-system overhead are outside this scan's totals.
/// </summary>
public sealed record ScanSnapshot(
    long Nodes, long Files, long Directories, long LogicalBytes, long NamedLogicalBytes,
    long AllocatedBytes, long DuplicateHardLinks, long Errors, long UnknownSizes,
    long UnknownIdentities, ScanState State)
{
    internal static ScanSnapshot Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, ScanState.Running);
    public string? RefreshStatus { get; init; }
}

public sealed record ScanUpdate(long Sequence, ScanUpdateKind Kind, ScanSnapshot Snapshot,
    ScanNode? Node = null, ScanError? Error = null);
