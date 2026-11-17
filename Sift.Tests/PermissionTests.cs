using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static void TestPermissions(string root)
    {
        var folder = files.CreateDirectory(Path.Combine(root, "permissions")).FullName;
        var restricted = files.CreateDirectory(Path.Combine(folder, "restricted")).FullName;
        files.WriteAllText(Path.Combine(restricted, "blocked.txt"), "blocked");
        files.WriteAllText(Path.Combine(folder, "allowed.txt"), "allowed");
        Throws<NotSupportedException>(() => files.ChangeDirectoryAccess(restricted), "Unverifiable ACL mutation refused");

        // İşletim sistemi ACL'sine dokunmadan aynı hata işleme yolları sınanır.
        var service = new FileListingService(files.ReadAttributes, path =>
            string.Equals(path, restricted, StringComparison.OrdinalIgnoreCase)
                ? throw new UnauthorizedAccessException("Simulated access denial.")
                : files.EnumerateEntries(path));
        Throws<UnauthorizedAccessException>(() => service.Scan(restricted, new()), "Denied root reported");
        var result = service.Scan(folder, new(false, true));
        Check(result.SkippedItems == 1 && result.Files.Count == 1, "Denied child skipped, other results retained");
    }
}
