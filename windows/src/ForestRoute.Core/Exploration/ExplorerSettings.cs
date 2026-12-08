using System.Text.Json;
using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Exploration;

public sealed class ExplorerSettings(string? directory = null)
{
    private readonly string _directory = directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForestRoute");
    private sealed record Settings(string? LastScanRoot);

    public async Task<string?> LoadLastRootAsync()
    {
        try
        {
            string json = await File.ReadAllTextAsync(Path.Combine(_directory, "settings.json")).ConfigureAwait(false);
            return JsonSerializer.Deserialize<Settings>(json)?.LastScanRoot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // Atomic replacement prevents an interrupted write from damaging the previous setting.
    public async Task SaveLastRootAsync(string root)
    {
        Directory.CreateDirectory(_directory);
        string temporary = Path.Combine(_directory, "settings.json.tmp");
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new Settings(root))).ConfigureAwait(false);
        File.Move(temporary, Path.Combine(_directory, "settings.json"), overwrite: true);
    }

    public static Task<string[]> GetDriveRootsAsync() => Task.Run(() =>
        DriveInfo.GetDrives().Select(drive => drive.Name).ToArray());

    public async Task<string[]> LoadExclusionsAsync() => (await LoadScanExclusionsAsync().ConfigureAwait(false)).Rules;

    public async Task<ScanExclusionSettings> LoadScanExclusionsAsync()
    {
        try
        {
            string json = await File.ReadAllTextAsync(Path.Combine(_directory, "exclusions.json")).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            // Existing installations saved just a string array. Keep every user rule
            // and enable cloud exclusions by default when migrating that format.
            var settings = document.RootElement.ValueKind == JsonValueKind.Array
                ? new ScanExclusionSettings { Rules = document.RootElement.Deserialize<string[]>()! }
                : document.RootElement.Deserialize<ScanExclusionSettings>();
            if (settings?.Rules is null || settings.Rules.Any(rule => rule is null)) return new();
            return settings with
            { Rules = ScanExclusions.Normalize(settings.Rules), CloudStorage = settings.CloudStorage ?? new() };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { return new(); }
    }

    public async Task SaveExclusionsAsync(IEnumerable<string> rules)
    {
        var settings = await LoadScanExclusionsAsync().ConfigureAwait(false);
        await SaveScanExclusionsAsync(settings with { Rules = ScanExclusions.Normalize(rules) }).ConfigureAwait(false);
    }

    public async Task SaveScanExclusionsAsync(ScanExclusionSettings settings)
    {
        var normalized = settings with { Rules = ScanExclusions.Normalize(settings.Rules) };
        Directory.CreateDirectory(_directory);
        string destination = Path.Combine(_directory, "exclusions.json");
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(normalized)).ConfigureAwait(false);
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
