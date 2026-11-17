using Sift.Models;
using System.Security;

namespace Sift.Services;

public sealed class FileListingService
{
    private readonly Func<string, FileAttributes> readAttributes;
    private readonly Func<string, IEnumerable<string>> enumerateEntries;

    // Testler öznitelikleri değiştirmek yerine kontrollü metadata sağlayabilir.
    public FileListingService(Func<string, FileAttributes>? readAttributes = null,
        Func<string, IEnumerable<string>>? enumerateEntries = null)
    {
        this.readAttributes = readAttributes ?? File.GetAttributes;
        this.enumerateEntries = enumerateEntries ?? Directory.EnumerateFileSystemEntries;
    }

    public ScanResult Scan(string folderPath, ScanOptions options, CancellationToken cancellationToken = default)
    {
        var files = new List<FileItem>();

        var pending = new Stack<string>();
        pending.Push(folderPath);
        int skipped = 0;
        while (pending.TryPop(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (var path in enumerateEntries(folder))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var attributes = readAttributes(path);
                        // Bağlantıları izlemeyerek döngüleri önleriz.
                        if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (!options.ShowHidden && (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (options.IncludeSubfolders) pending.Push(path);
                            continue;
                        }
                        var info = new FileInfo(path);
                        files.Add(new FileItem
                        {
                            FullPath = info.FullName, Name = info.Name, Extension = info.Extension,
                            SizeInBytes = info.Length, LastModified = info.LastWriteTime
                        });
                    }
                    catch (Exception ex) when (IsReadError(ex)) { skipped++; }
                }
            }
            catch (Exception ex) when (IsReadError(ex))
            {
                if (folder == folderPath) throw;
                skipped++;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new ScanResult(files.OrderBy(file => file.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), skipped);
    }

    private static bool IsReadError(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException;
}
