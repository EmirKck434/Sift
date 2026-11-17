using Sift.Models;

namespace Sift.Services;

public enum FileSortColumn { Name, Extension, Size, LastModified, Location }

public sealed class FileSortingService
{
    public List<FileItem> Sort(IEnumerable<FileItem> files, FileSortColumn column, bool descending)
    {
        IOrderedEnumerable<FileItem> ordered = column switch
        {
            FileSortColumn.Size => Order(files, f => f.SizeInBytes, descending),
            FileSortColumn.LastModified => Order(files, f => f.LastModified, descending),
            FileSortColumn.Extension => OrderText(files, f => f.Extension, descending),
            FileSortColumn.Location => OrderText(files, f => f.Location, descending),
            _ => OrderText(files, f => f.Name, descending)
        };
        return ordered.ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(f => f.FullPath, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static IOrderedEnumerable<FileItem> Order<T>(IEnumerable<FileItem> files, Func<FileItem, T> key, bool descending)
        => descending ? files.OrderByDescending(key) : files.OrderBy(key);

    private static IOrderedEnumerable<FileItem> OrderText(IEnumerable<FileItem> files, Func<FileItem, string> key, bool descending)
        => descending ? files.OrderByDescending(key, StringComparer.CurrentCultureIgnoreCase)
            : files.OrderBy(key, StringComparer.CurrentCultureIgnoreCase);
}
