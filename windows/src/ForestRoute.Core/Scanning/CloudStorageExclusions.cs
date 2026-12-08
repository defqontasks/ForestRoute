using System.Text.Json.Serialization;

namespace ForestRoute.Core.Scanning;

/// <summary>Only the four supported providers' known Windows user folders.</summary>
public sealed record CloudStorageExclusions
{
    public bool OneDrive { get; init; } = true;
    public bool ICloud { get; init; } = true;
    public bool Dropbox { get; init; } = true;
    public bool GoogleDrive { get; init; } = true;

    [JsonIgnore]
    public bool AllExcluded => OneDrive && ICloud && Dropbox && GoogleDrive;

    public static CloudStorageExclusions SetAll(bool exclude) => new()
    { OneDrive = exclude, ICloud = exclude, Dropbox = exclude, GoogleDrive = exclude };

    public string[] GetRules() => GetRules(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable);

    // No provider APIs, directory traversal, configuration-file reads or network access.
    // Absolute patterns are anchored to the user's home, never matched by name at every depth.
    internal string[] GetRules(string userProfile, Func<string, string?> environment)
    {
        List<string> rules = [];
        if (Path.IsPathFullyQualified(userProfile))
        {
            if (OneDrive) { AddHome("OneDrive"); AddHome("OneDrive - *"); }
            if (ICloud) { AddHome("iCloudDrive"); AddHome(@"Pictures\iCloud Photos"); }
            if (Dropbox) { AddHome("Dropbox"); AddHome("Dropbox (*)"); }
            if (GoogleDrive) AddHome("Google Drive");
        }
        if (OneDrive)
        {
            foreach (string variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            {
                string? path = environment(variable);
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) continue;
                try { rules.Add(WindowsPath.Normalize(path)); }
                catch (ArgumentException) { } // Ignore malformed environment values, not arbitrary folders.
            }
        }
        return ScanExclusions.Normalize(rules);

        void AddHome(string relative) => rules.Add(Path.Combine(userProfile, relative));
    }
}
