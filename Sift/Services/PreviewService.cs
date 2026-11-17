using System.Security;
using System.Security.Cryptography;
using Sift.Models;

namespace Sift.Services;

public sealed class PreviewService
{
    private readonly FileListingService listingService;
    private readonly RuleMatchingService matchingService = new();
    private readonly FileSnapshotService snapshots = new();

    public PreviewService(FileListingService? listingService = null)
        => this.listingService = listingService ?? new FileListingService();

    public PreviewResult Create(string sourceFolder, ScanOptions options, IReadOnlyList<OrganizationRule> rules, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string sourceRoot = PreviewPathService.NormalizeFolder(sourceFolder);
        if (!rules.Any(r => r.IsActive)) return new PreviewResult([], 0, "Aktif kural yok. Kurallar sekmesinde bir kural oluşturun veya aktif yapın.");
        var scan = listingService.Scan(sourceRoot, options, cancellationToken);
        return Build(scan.Files, sourceRoot, rules, cancellationToken) with { UnreadableItems = scan.SkippedItems };
    }

    public PreviewResult Build(IReadOnlyList<FileItem> files, string sourceFolder, IReadOnlyList<OrganizationRule> rules, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string sourceRoot = PreviewPathService.NormalizeFolder(sourceFolder);
        var activeRules = rules.Where(r => r.IsActive).ToList();
        var targetFolders = new List<string>();
        foreach (var rule in activeRules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string target = PreviewPathService.NormalizeFolder(rule.TargetFolder);
                if (PreviewPathService.IsInside(target, sourceRoot)) targetFolders.Add(target);
            }
            catch (Exception ex) when (IsPathError(ex)) { /* Hata, eşleşen dosyanın satırında açıklanır. */ }
        }

        var items = new List<PreviewItem>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = new PreviewItem { FileName = file.Name, SourcePath = file.FullPath, Status = PreviewStatus.NoMatch };
            try
            {
                string source = Path.GetFullPath(file.FullPath);
                if (!PreviewPathService.IsInside(source, sourceRoot))
                {
                    items.Add(item with { Status = PreviewStatus.Skipped, Detail = "Dosya seçilen kaynak klasörün dışında." });
                    continue;
                }
                if (!string.Equals(Path.GetFileName(source), file.Name, StringComparison.OrdinalIgnoreCase)
                    || file.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new ArgumentException("Dosya adı kaynak yolu ile uyuşmuyor.");
                // Tarama sırasında bir üst klasör bağlantıya dönüşmüş olabilir.
                PreviewPathService.CheckFolderAncestors(Path.GetDirectoryName(source)!);
                var attributes = File.GetAttributes(source);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new IOException("Kaynak artık normal bir dosya değil veya bağlantıya dönüşmüş.");
                var current = new FileInfo(source);
                if (current.Length != file.SizeInBytes || current.LastWriteTime != file.LastModified)
                    throw new IOException("Dosya taramadan sonra değişti. Önizlemeyi yeniden oluşturun.");

                // Liste sırası önceliktir; hedef sorunu varsa daha düşük kurala geçilmez.
                var rule = activeRules.FirstOrDefault(r => matchingService.MatchesConditions(file, r));
                if (rule is not null) item = item with { RuleId = rule.Id, RuleName = rule.Name, TargetFolder = rule.TargetFolder };
                if (targetFolders.Any(target => PreviewPathService.IsInside(source, target)))
                {
                    items.Add(item with { Status = PreviewStatus.Skipped, Detail = "Dosya, kaynak ağacındaki bir aktif kuralın hedef klasöründe. Yeniden düzenleme önlendi." });
                    continue;
                }
                if (rule is null) { items.Add(item); continue; }
                if (string.IsNullOrWhiteSpace(rule.TargetFolder))
                    throw new ArgumentException("Eşleşen kuralda hedef klasör belirtilmemiş.");
                string destinationFolder = PreviewPathService.NormalizeFolder(rule.TargetFolder);
                string destination = Path.Combine(destinationFolder, file.Name);
                item = item with { TargetFolder = destinationFolder, DestinationPath = destination };
                if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(item with { Status = PreviewStatus.Skipped, Detail = "Kaynak ve hedef dosya yolu aynı." });
                    continue;
                }
                PreviewPathService.CheckFolderAncestors(destinationFolder);
                bool exists = PreviewPathService.GetAttributesIfPresent(destination) is not null;
                FileSnapshot? snapshot = exists ? null : snapshots.Capture(source, cancellationToken);
                if (snapshot is not null && (snapshot.Length != file.SizeInBytes
                    || snapshot.LastWriteTimeUtc != file.LastModified.ToUniversalTime()))
                    throw new IOException("Dosya önizleme hesaplanırken değişti. Yeniden oluşturun.");
                items.Add(item with
                {
                    SourceSnapshot = snapshot,
                    Status = exists ? PreviewStatus.Conflict : PreviewStatus.Planned,
                    Detail = exists ? "Hedefte aynı isimli dosya veya klasör bulunuyor. Üzerine yazılmaz."
                        : "Yalnızca planlandı. Dosya taşınmadı; hedef klasör oluşturulmadı."
                });
            }
            catch (Exception ex) when (IsPathError(ex))
            {
                items.Add(item with { Status = PreviewStatus.Skipped, Detail = "Yol veya dosya bilgisi kontrol edilemedi: " + ex.Message });
            }
        }

        var collisions = items.Where(i => i.Status is PreviewStatus.Planned or PreviewStatus.Conflict)
            .GroupBy(i => i.DestinationPath, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((items[index].Status is PreviewStatus.Planned or PreviewStatus.Conflict) && collisions.Contains(items[index].DestinationPath))
                items[index] = items[index] with { Status = PreviewStatus.Conflict, Detail = "Birden fazla kaynak dosya aynı hedef dosya yoluna denk geliyor. Hiçbiri taşınmaz." };
        }
        return new PreviewResult(items, 0);
    }

    private static bool IsPathError(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException or CryptographicException;
}
