using System.Text.Json;

namespace ForestRoute.Core.Chrome;

/// <summary>Local presentation preferences, kept separate from scanner settings.</summary>
public sealed class ChromePreferences
{
    public static ChromePreferences Current { get; } = new();
    private readonly string _path;
    private readonly Dictionary<string, bool> _advanced = new(StringComparer.Ordinal);
    public bool DiskCleanerExpanded { get; private set; } = true;
    public bool LastSaveSucceeded { get; private set; } = true;

    private sealed record SavedPreferences(bool DiskCleanerExpanded = true,
        Dictionary<string, bool>? AdvancedSections = null);

    public ChromePreferences(string? directory = null)
    {
        _path = Path.Combine(directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForestRoute"), "chrome.json");
        try
        {
            var saved = JsonSerializer.Deserialize<SavedPreferences>(File.ReadAllText(_path));
            if (saved is null) return;
            DiskCleanerExpanded = saved.DiskCleanerExpanded;
            if (saved.AdvancedSections is not null)
                foreach (var entry in saved.AdvancedSections)
                    _advanced[entry.Key] = entry.Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public bool IsAdvanced(string section) => _advanced.GetValueOrDefault(section);

    public void SetAdvanced(string section, bool advanced)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(section);
        _advanced[section] = advanced;
        Save();
    }

    public void SetDiskCleanerExpanded(bool expanded)
    {
        DiskCleanerExpanded = expanded;
        Save();
    }

    private void Save()
    {
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new SavedPreferences(DiskCleanerExpanded, _advanced)));
            File.Move(temporary, _path, overwrite: true);
            LastSaveSucceeded = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only profile must not prevent navigation or changing the current view.
            LastSaveSucceeded = false;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
