using System.Collections.Concurrent;
using System.ComponentModel;
using System.Security;
using System.Text.Json;

namespace ForestRoute.Core.Scanning;

/// <summary>
/// Journal deltas invalidate directory listings and every cached alias of a changed ID.
/// The ordinary walker still applies exclusions, reparse policy and hard-link accounting.
/// Only entries reached in this scan are saved, so removed subtrees cannot reappear.
/// </summary>
internal sealed class CachedScanFileSystem : IScanFileSystem
{
    private readonly IScanFileSystem _inner;
    private readonly ScanCacheStore _store;
    private readonly string _root, _volume, _policy;
    private readonly JournalCheckpoint? _checkpoint;
    private readonly Dictionary<string, CachedEntry> _cached = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedEntry[]> _children = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirty = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _replaced = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CachedEntry> _observed = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _reuse;
    internal string Status { get; private set; }

    internal CachedScanFileSystem(string root, ScanOptions options, IScanFileSystem inner,
        ScanCacheStore store, IUsnJournal journal, CancellationToken token)
    {
        _root = root; _inner = inner; _store = store; _policy = ScanCacheStore.Policy(options);
        var probe = journal.Query(root);
        _volume = probe.Volume;
        _checkpoint = probe.State is { } state ? new(state.JournalId, state.NextUsn) : null;
        Status = "Full scan: " + (probe.Failure ?? "no reusable cache");
        try
        {
            if (options.ForceFullRescan)
            {
                store.Invalidate(root, _volume);
                Status = "Full scan: forced rescan; cache invalidated";
                return;
            }
            var cache = store.Load(root, _volume, _policy);
            if (cache is null || probe.State is null) return;
            if (cache.Journal is null) { Status = "Full scan: cache has no USN checkpoint"; return; }
            var current = probe.State;
            if (current.JournalId != cache.Journal.JournalId)
            { Status = "Full scan: USN journal ID changed"; return; }
            if (cache.Journal.LastUsn < Math.Max(current.FirstUsn, current.LowestValidUsn) ||
                cache.Journal.LastUsn > current.NextUsn || current.NextUsn - cache.Journal.LastUsn > WindowsUsnJournal.MaxDeltaBytes)
            { Status = "Full scan: USN journal gap is too large or no longer available"; return; }
            if (cache.Entries.Any(item => !item.Entry.IsReparse && item.Metadata.Identity is null))
            { Status = "Full scan: cached file identities are incomplete"; return; }

            var changes = journal.Read(_volume, cache.Journal, current.NextUsn, token);
            if (changes.Failure is { } failure) { Status = "Full scan: " + failure; return; }
            foreach (var item in cache.Entries) _cached.Add(item.Path, item);
            foreach (var group in cache.Entries.Where(item => item.ParentPath is not null).GroupBy(item => item.ParentPath!, StringComparer.OrdinalIgnoreCase))
                _children.Add(group.Key, group.ToArray());
            var identities = cache.Entries.Where(item => item.Metadata.Identity.HasValue)
                .GroupBy(item => (item.Metadata.Identity!.Value.Low, item.Metadata.Identity.Value.High))
                .ToDictionary(group => group.Key, group => group.ToArray());
            foreach (var change in changes.Changes)
            {
                token.ThrowIfCancellationRequested();
                if (identities.TryGetValue((change.ParentLow, change.ParentHigh), out var parents))
                    foreach (var parent in parents) _dirty.Add(parent.Path);
                if (identities.TryGetValue((change.FileLow, change.FileHigh), out var aliases))
                    foreach (var alias in aliases)
                    {
                        _dirty.Add(alias.ParentPath ?? root);
                        // Directory moves, replacement, ACL and reparse changes can affect descendants.
                        if (alias.Entry.IsDirectory) _replaced.TryAdd(alias.Path, 0);
                    }
            }
            _reuse = true;
            Status = changes.Changes.Count == 0 ? "Cache hit: USN journal reports no changes" :
                $"USN incremental refresh: {changes.Changes.Count:N0} journal records";
        }
        catch (Exception ex) when (IsCacheError(ex)) { Status = "Full scan: cache unavailable (" + ex.Message + ")"; }
    }

    private bool CanReuse(string path)
    {
        if (!_reuse || _dirty.Contains(path)) return false;
        // Walk ancestors instead of copying/scanning every invalidated subtree per file.
        for (string? ancestor = path; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
            if (_replaced.ContainsKey(ancestor)) return false;
        return true;
    }

    public FileEntry ReadEntry(string path) => _inner.ReadEntry(path);

    public IEnumerable<FileEntry> Enumerate(string directory, CancellationToken token)
    {
        if (CanReuse(directory) && _cached.TryGetValue(directory, out var cached) && cached.Enumerated)
        {
            // Never replay descendants through a directory that has become a junction/placeholder.
            var current = _inner.ReadEntry(directory);
            if (current.IsDirectory && !current.IsReparse && !ScanPolicy.IsNotLocal(current.Attributes) &&
                _inner.ReadMetadata(directory, current) is { } metadata &&
                !ScanPolicy.IsNotLocal(metadata.Attributes ?? current.Attributes) && metadata.Identity == cached.Metadata.Identity)
            {
                foreach (var child in _children.GetValueOrDefault(directory, []))
                { token.ThrowIfCancellationRequested(); yield return child.Entry; }
                MarkEnumerated(directory);
                yield break;
            }
            _replaced.TryAdd(directory, 0);
        }
        foreach (var entry in _inner.Enumerate(directory, token)) yield return entry;
        MarkEnumerated(directory);
    }

    private void MarkEnumerated(string path) => _observed.AddOrUpdate(path,
        _ => throw new InvalidOperationException("Directory metadata must precede enumeration."),
        (_, item) => item with { Enumerated = true });

    public FileMetadata ReadMetadata(string path, FileEntry entry)
    {
        string? parent = path.Equals(_root, StringComparison.OrdinalIgnoreCase) ? null : Path.GetDirectoryName(path);
        FileMetadata metadata;
        if (parent is not null && CanReuse(parent) && CanReuse(path) && _cached.TryGetValue(path, out var cached) && cached.Entry == entry)
            metadata = cached.Metadata;
        else
        {
            metadata = _inner.ReadMetadata(path, entry);
            if (_cached.TryGetValue(path, out var previous) && previous.Metadata.Identity != metadata.Identity)
            {
                if (parent is null) { _reuse = false; Status = "Full scan: scan root identity changed"; }
                else if (entry.IsDirectory) _replaced.TryAdd(path, 0);
            }
        }
        _observed[path] = new(path, parent, entry, metadata, false);
        return metadata;
    }

    internal void Save(ScanSnapshot snapshot, CancellationToken token)
    {
        // Partial scans must never replace a complete snapshot or advance its checkpoint.
        if (_observed.IsEmpty || snapshot.Errors != 0 || snapshot.UnknownIdentities != 0) return;
        try { _store.Save(new(1, _root, _volume, _policy, _checkpoint, _observed.Values.ToArray()), token); }
        catch (Exception ex) when (IsCacheError(ex)) { Status += "; cache could not be saved: " + ex.Message; }
    }

    private static bool IsCacheError(Exception ex) => ex is IOException or UnauthorizedAccessException or
        SecurityException or JsonException or Win32Exception;
}
