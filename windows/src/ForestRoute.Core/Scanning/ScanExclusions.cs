using System.IO.Enumeration;

namespace ForestRoute.Core.Scanning;

/// <summary>Names/globs match at any depth; paths are absolute or relative to the scan root.</summary>
public static class ScanExclusions
{
    public static string[] Defaults =>
    [
        "$Recycle.Bin", "System Volume Information", "pagefile.sys", "hiberfil.sys", "swapfile.sys",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForestRoute", "cache"),
    ];

    public static string[] Normalize(IEnumerable<string> rules) => rules
        .Select(rule => Path.TrimEndingDirectorySeparator(rule.Trim().Replace('/', '\\')))
        .Where(rule => rule.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static bool Matches(string path, string root, IReadOnlyList<string> rules)
    {
        path = WithoutExtendedPrefix(path);
        root = WithoutExtendedPrefix(root);
        string relative = Path.GetRelativePath(root, path);
        foreach (string rule in rules)
        {
            if (!rule.Contains('\\') && !rule.Contains(':'))
            {
                if (FileSystemName.MatchesSimpleExpression(rule, Path.GetFileName(path), ignoreCase: true)) return true;
            }
            else
            {
                string pattern = WithoutExtendedPrefix(rule);
                string? candidate = Path.IsPathFullyQualified(pattern) ? path : relative;
                if (pattern.IndexOfAny(['*', '?']) < 0)
                {
                    if (candidate.Equals(pattern, StringComparison.OrdinalIgnoreCase) ||
                        candidate.StartsWith(pattern.EndsWith('\\') ? pattern : pattern + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                    continue;
                }
                // Match ancestor folders as well, including a directly selected child
                // of an excluded provider root whose rule contains a wildcard.
                // MatchesSimpleExpression treats backslashes as escape characters.
                string expression = pattern.Replace('\\', '/');
                while (!string.IsNullOrEmpty(candidate))
                {
                    if (FileSystemName.MatchesSimpleExpression(expression, candidate.Replace('\\', '/'), ignoreCase: true)) return true;
                    candidate = Path.GetDirectoryName(candidate);
                }
            }
        }
        return false;
    }

    private static string WithoutExtendedPrefix(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path[8..] :
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
}
