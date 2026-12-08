namespace ForestRoute.Core.Scanning;

internal static class WindowsPath
{
    internal static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = path.Replace('/', '\\');
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.IndexOfAny(['*', '\0']) >= 0)
            throw new ArgumentException("Choose a file-system folder path, not a device or wildcard.", nameof(path));
        string full = Path.GetFullPath(path);
        string pathBody = full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full[4..] : full;
        if (pathBody.Contains('?'))
            throw new ArgumentException("Wildcard paths are not supported.", nameof(path));
        // GetFullPath preserves an existing extended prefix; keep roots' final slash.
        return Path.TrimEndingDirectorySeparator(full);
    }

    internal static string Extended(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path :
        path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
}
