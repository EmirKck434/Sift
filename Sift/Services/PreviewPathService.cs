namespace Sift.Services;

public static class PreviewPathService
{
    public static string NormalizeFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\"))
            throw new ArgumentException("Enter a valid full destination folder path.");
        string fullPath = Path.GetFullPath(path);
        string root = Path.GetPathRoot(fullPath)!;
        foreach (string segment in fullPath[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            string stem = segment.Split('.')[0];
            bool reserved = stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
                || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                    && "123456789¹²³".Contains(stem[3]));
            if (segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || segment.EndsWith('.') || segment.EndsWith(' ') || reserved)
                throw new ArgumentException("The destination folder path contains an invalid component.");
        }
        return Path.TrimEndingDirectorySeparator(fullPath);
    }

    public static bool IsInside(string path, string folder) => path.StartsWith(
        Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // File.Exists erişim hatalarını false'a çevirebildiği için doğrudan öznitelik okuruz.
    public static FileAttributes? GetAttributesIfPresent(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static void CheckFolderAncestors(string folder)
    {
        for (string? current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            var attributes = GetAttributesIfPresent(current);
            if (attributes is null) continue;
            if ((attributes & FileAttributes.Directory) == 0) throw new IOException("The folder path contains a file where a folder is required.");
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("The folder path contains a link and was skipped for safety.");
        }
    }
}
