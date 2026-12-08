using System.Text.Json;

namespace ForestRoute.Core.Comparison;

/// <summary>Portable, versioned metadata only. Loading never visits paths in the snapshot.</summary>
public static class ScanSnapshotStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static async Task<SavedScanSnapshot> LoadAsync(string path, CancellationToken token = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        SavedScanSnapshot snapshot;
        try
        {
            snapshot = await JsonSerializer.DeserializeAsync<SavedScanSnapshot>(stream, JsonOptions, token)
                .ConfigureAwait(false) ?? throw new InvalidDataException("This file is not a scan snapshot.");
        }
        catch (JsonException ex) { throw new InvalidDataException("This file is not a valid scan snapshot.", ex); }
        snapshot.Validate(token);
        return snapshot with
        {
            Root = SavedScanSnapshot.NormalizeRoot(snapshot.Root),
            Entries = Array.AsReadOnly(snapshot.Entries.ToArray()),
            Exclusions = Array.AsReadOnly(snapshot.Exclusions.ToArray()),
        };
    }

    public static async Task SaveAsync(string path, SavedScanSnapshot snapshot, CancellationToken token = default)
    {
        snapshot.Validate(token);
        string destination = Path.GetFullPath(path);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 65536, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, snapshot, JsonOptions, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
