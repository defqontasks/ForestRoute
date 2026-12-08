namespace ForestRoute.Core.Permissions;

/// <summary>Permission guidance only; never controls access to application features.</summary>
public sealed record FolderAccessNotice(AdministratorStatus Status)
{
    public bool CanRestart => Status == AdministratorStatus.Standard;
    public string StatusText => Status switch
    {
        AdministratorStatus.Elevated => "Running as administrator",
        AdministratorStatus.Standard => "Running with standard access",
        _ => "Administrator status unavailable",
    };
    public string Explanation => Status switch
    {
        AdministratorStatus.Elevated =>
            "Some protected folders remain inaccessible even as administrator because Windows restricts them to specific accounts or system services.",
        AdministratorStatus.Standard =>
            "Windows protects system folders and other users' folders. Standard access cannot read folders that require administrator permission. Restarting as administrator may let ForestRoute read more folders, but some protected folders may still be inaccessible.",
        _ => "Windows denied access to protected folders. ForestRoute could not determine this session's administrator status. Some folders are restricted to specific accounts or system services.",
    };
    public string Availability =>
        "Available scan results are still shown; totals may be incomplete. Disk Cleaner tools and the rest of ForestRoute remain available without administrator access. ForestRoute does not change folder permissions.";
    public string RestartExplanation =>
        "Restarting opens the Windows administrator (UAC) prompt. If approved, this session closes, including any scan in progress. Scan again in the new window. Save any results you need before restarting. Cancelling the prompt keeps this session running. ForestRoute never requests elevation automatically.";

    public string Summary(long skippedFolders)
    {
        string count = skippedFolders == 1 ? "1 folder was skipped" : $"{skippedFolders:N0} folders were skipped";
        return count + (Status == AdministratorStatus.Standard
            ? ". Windows permissions limit access to protected folders. Administrator access is optional."
            : ". Windows still restricts access to protected folders. Available totals may be incomplete.");
    }
}
