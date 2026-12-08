using ForestRoute.Core.Scanning;

namespace ForestRoute.Core.Exploration;

public sealed record ScanExclusionSettings
{
    public string[] Rules { get; init; } = ScanExclusions.Defaults;
    public CloudStorageExclusions CloudStorage { get; init; } = new();

    // Freeze effective rules at scan start. Cache keys, exports and comparison snapshots
    // already use these rules, so a provider change follows the same path as a glob edit.
    public string[] GetScanRules() => ScanExclusions.Normalize(Rules.Concat(CloudStorage.GetRules()));
}
