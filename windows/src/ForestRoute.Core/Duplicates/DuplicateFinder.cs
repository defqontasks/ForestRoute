using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Duplicates;

public sealed record DuplicateScanSnapshot(long Generation, string Root, ExplorerState State, IReadOnlyList<ScanNode> Nodes);
public enum DuplicateGroupKind { Copies, HardLinks }
public sealed record DuplicateFile(ScanNode Node, int KnownNames = 1)
{
    public string Path => ExplorerPaths.Display(Node.Path);
    public string Name => Node.Name;
    public string SizeText => Exploration.SizeText.Format(Node.LogicalSize);
    public bool HasHardLinks => KnownNames > 1 || Node.Flags.HasFlag(NodeFlags.HardLink);
    public string Detail => KnownNames > 1 ? $"{KnownNames:N0} hard-link names in this scan" :
        HasHardLinks ? "Has hard links; other names may be outside this scan" : "";
    public override string ToString() => Path;
}
public sealed record DuplicateGroup(DuplicateGroupKind Kind, long Size, string? Hash, IReadOnlyList<DuplicateFile> Files)
{
    public string Title => Kind == DuplicateGroupKind.HardLinks ? $"Hard links · {Files.Count:N0} names" : $"Duplicates · {Files.Count:N0} distinct files";
    public string Detail => $"{SizeText.Format(Size)} each · {Files[0].Name}";
    public override string ToString() => Title + " · " + Detail;
}
public sealed record DuplicateIssue(string Path, string Message);
public sealed record DuplicateProgress(int Completed, int Candidates);
public sealed record DuplicateResult(DuplicateScanSnapshot Scan, IReadOnlyList<DuplicateGroup> Copies,
    IReadOnlyList<DuplicateGroup> HardLinks, int HashedFiles, int SkippedFiles, IReadOnlyList<DuplicateIssue> Issues);

internal interface IDuplicateContentReader
{
    string Hash(ScanNode node, CancellationToken token);
}

/// <summary>Analyzes an immutable Disk Usage snapshot; never enumerates directories.</summary>
public sealed class DuplicateFinder
{
    private readonly IDuplicateContentReader _reader;
    public DuplicateFinder() : this(new WindowsDuplicateContentReader()) { }
    internal DuplicateFinder(IDuplicateContentReader reader) => _reader = reader;

    public Task<DuplicateResult> FindAsync(DuplicateScanSnapshot scan, CancellationToken token = default,
        IProgress<DuplicateProgress>? progress = null) => Task.Run(() => Find(scan, token, progress), token);

    private DuplicateResult Find(DuplicateScanSnapshot scan, CancellationToken token, IProgress<DuplicateProgress>? progress)
    {
        Dictionary<FileIdentity, List<ScanNode>> identities = [];
        int skipped = 0;
        foreach (ScanNode node in scan.Nodes)
        {
            token.ThrowIfCancellationRequested();
            if (node.IsDirectory) continue;
            if (!IsEligible(node)) { skipped++; continue; }
            if (!identities.TryGetValue(node.Identity!.Value, out var names))
                identities.Add(node.Identity.Value, names = []);
            names.Add(node);
        }

        List<DuplicateGroup> links = [];
        List<DuplicateFile> representatives = [];
        foreach (var names in identities.Values)
        {
            token.ThrowIfCancellationRequested();
            names.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
            // One physical file may have several names. Only one name enters content matching.
            representatives.Add(new(names[0], names.Count));
            if (names.Count > 1 || names[0].Flags.HasFlag(NodeFlags.HardLink))
                links.Add(new(DuplicateGroupKind.HardLinks, names[0].LogicalSize, null,
                    names.Select(n => new DuplicateFile(n, names.Count)).ToArray()));
        }

        // Only sizes shared by distinct identities warrant any content reads.
        var buckets = representatives.GroupBy(f => f.Node.LogicalSize).Where(g => g.Count() > 1)
            .OrderByDescending(g => g.Key).ToArray();
        int total = buckets.Sum(g => g.Count()), attempted = 0, hashed = 0;
        progress?.Report(new(0, total));
        var progressClock = Stopwatch.StartNew();
        List<DuplicateGroup> copies = [];
        List<DuplicateIssue> issues = [];
        foreach (var bucket in buckets)
        {
            Dictionary<string, List<DuplicateFile>> hashes = new(StringComparer.Ordinal);
            foreach (var file in bucket)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    string hash = _reader.Hash(file.Node, token);
                    hashed++;
                    if (!hashes.TryGetValue(hash, out var files)) hashes.Add(hash, files = []);
                    files.Add(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or SecurityException)
                {
                    skipped++;
                    // Bound UI diagnostics for scans of inaccessible trees.
                    if (issues.Count < 100) issues.Add(new(file.Path, ex.Message));
                }
                attempted++;
                if (attempted == total || progressClock.ElapsedMilliseconds >= 100)
                {
                    progress?.Report(new(attempted, total));
                    progressClock.Restart();
                }
            }
            foreach (var pair in hashes.Where(pair => pair.Value.Count > 1))
                copies.Add(new(DuplicateGroupKind.Copies, bucket.Key, pair.Key, pair.Value.ToArray()));
        }
        token.ThrowIfCancellationRequested();
        return new(scan, copies.OrderByDescending(g => g.Size).ThenBy(g => g.Files[0].Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            links.OrderByDescending(g => g.Size).ThenBy(g => g.Files[0].Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            hashed, skipped, issues);
    }

    internal static bool IsEligible(ScanNode node) => !node.IsDirectory && node.Identity is not null &&
        node.SkipReason == SkipReason.None && node.LogicalSize >= 0 && !node.IsReparsePoint &&
        (node.Flags & (NodeFlags.Error | NodeFlags.Excluded | NodeFlags.OnlineOnly | NodeFlags.CloudPlaceholder |
            NodeFlags.IdentityUnknown | NodeFlags.SizeUnknown)) == 0;
}
