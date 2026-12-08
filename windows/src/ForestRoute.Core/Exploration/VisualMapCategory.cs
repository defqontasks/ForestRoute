namespace ForestRoute.Core.Exploration;

public enum VisualMapCategory { Folders, Documents, Images, Video, Audio, Archives, Applications, Code, Other, Grouped }

public static class VisualMapCategories
{
    public static VisualMapCategory For(VisualMapNode node)
    {
        if (node.IsAggregate) return VisualMapCategory.Grouped;
        if (node.Entry.IsDirectory) return VisualMapCategory.Folders;
        return System.IO.Path.GetExtension(node.Entry.Name).ToLowerInvariant() switch
        {
            ".txt" or ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".csv" or ".rtf" or ".odt" => VisualMapCategory.Documents,
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".svg" or ".webp" or ".heic" or ".tif" or ".tiff" or ".ico" => VisualMapCategory.Images,
            ".mp4" or ".mkv" or ".mov" or ".avi" or ".wmv" or ".webm" => VisualMapCategory.Video,
            ".mp3" or ".wav" or ".flac" or ".m4a" or ".aac" or ".ogg" or ".wma" => VisualMapCategory.Audio,
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".bz2" or ".xz" => VisualMapCategory.Archives,
            ".exe" or ".dll" or ".msi" or ".msix" or ".appx" => VisualMapCategory.Applications,
            ".cs" or ".xaml" or ".js" or ".ts" or ".tsx" or ".jsx" or ".py" or ".html" or ".css" or ".json" or ".xml" or ".md" or ".cpp" or ".h" or ".ps1" => VisualMapCategory.Code,
            _ => VisualMapCategory.Other,
        };
    }
}
