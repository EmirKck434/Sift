using Sift.Models;

namespace Sift.Services;

public sealed class FileListingService
{
    public List<FileItem> GetFiles(string folderPath)
    {
        var files = new List<FileItem>();

        // Yalnızca seçilen klasör okunur; alt klasörlere girilmez.
        foreach (var path in Directory.EnumerateFiles(folderPath, "*", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(path);
            files.Add(new FileItem
            {
                Name = info.Name,
                Extension = info.Extension,
                SizeInBytes = info.Length,
                LastModified = info.LastWriteTime
            });
        }

        return files.OrderBy(file => file.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
