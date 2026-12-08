using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ForestRoute.Core.Scanning;

internal sealed record CachedEntry(string Path, string? ParentPath, FileEntry Entry,
    FileMetadata Metadata, bool Enumerated);
internal sealed record JournalCheckpoint(ulong JournalId, long LastUsn);
internal sealed record CachedScan(int Version, string Root, string Volume, string Policy,
    JournalCheckpoint? Journal, CachedEntry[] Entries);

internal sealed class ScanCacheStore(string? directory = null)
{
    internal string DirectoryPath { get; } = directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForestRoute", "cache");

    internal string CachePath(string root, string volume) => Path.Combine(DirectoryPath,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            root.ToUpperInvariant() + "\n" + volume.ToUpperInvariant()))) + ".json");

    internal static string Policy(ScanOptions options) => JsonSerializer.Serialize(new
    { PlaceholderPolicy = 2, options.SkipSystemDirectories, Exclusions = ScanExclusions.Normalize(options.Exclusions) });

    internal CachedScan? Load(string root, string volume, string policy)
    {
        string path = CachePath(root, volume);
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        var cache = JsonSerializer.Deserialize<CachedScan>(stream);
        if (cache is null || cache.Version != 1 || !string.Equals(cache.Root, root, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(cache.Volume, volume, StringComparison.OrdinalIgnoreCase) ||
            cache.Policy != policy || cache.Entries is not { Length: > 0 }) return null;
        var entries = new Dictionary<string, CachedEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in cache.Entries)
        {
            if (item is null || item.Entry is null || item.Metadata is null || string.IsNullOrEmpty(item.Path) ||
                !entries.TryAdd(item.Path, item)) return null;
            if (item.Path.Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                if (item.ParentPath is not null || !item.Entry.IsDirectory) return null;
            }
            else if (item.ParentPath is null || string.IsNullOrEmpty(item.Entry.Name) ||
                item.Entry.Name is "." or ".." || item.Entry.Name.IndexOfAny(['\\', '/', ':']) >= 0 ||
                !item.Path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + "\\", StringComparison.OrdinalIgnoreCase) ||
                !item.Path.Equals(Path.Combine(item.ParentPath, item.Entry.Name), StringComparison.OrdinalIgnoreCase)) return null;
        }
        if (!entries.ContainsKey(root)) return null;
        foreach (var item in entries.Values)
            if (item.ParentPath is { } parent && (!entries.TryGetValue(parent, out var directoryEntry) ||
                !directoryEntry.Entry.IsDirectory || directoryEntry.Entry.IsReparse || !directoryEntry.Enumerated)) return null;
        return cache;
    }

    internal void Invalidate(string root, string volume) => File.Delete(CachePath(root, volume));

    internal void Save(CachedScan cache, CancellationToken token)
    {
        Directory.CreateDirectory(DirectoryPath);
        string destination = CachePath(cache.Root, cache.Volume);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, cache);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
