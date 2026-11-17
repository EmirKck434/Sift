using System.Security;
using System.Security.Cryptography;
using Sift.Models;

namespace Sift.Services;

public sealed class FileMoveService
{
    private readonly IFileMoveStore store;
    public FileMoveService(IFileMoveStore? store = null) => this.store = store ?? new FileMoveStore();

    public FileMoveResult Execute(FileMoveRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Items);
        // Çağıran UI onayı/güncelliği sağlar; servis diski ayrıca yeniden kontrol eder.
        var plan = request.Items.ToArray();
        if (!request.IsConfirmed || !request.IsPreviewCurrent)
            return new FileMoveResult(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped,
                !request.IsConfirmed ? "Kullanıcı onayı yok; işlem yapılmadı." : "Önizleme güncel değil; işlem yapılmadı.")).ToArray());

        var candidates = plan.Where(p => p.Status == PreviewStatus.Planned).ToList();
        var duplicateSources = Duplicates(candidates.Select(p => p.SourcePath));
        var duplicateDestinations = Duplicates(candidates.Select(p => p.DestinationPath));
        var plannedSources = candidates.Select(p => PathKey(p.SourcePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = new List<FileMoveItem>();
        foreach (var item in plan)
        {
            if (item.Status != PreviewStatus.Planned)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped, "Önizleme durumu taşımaya uygun değil: " + item.StatusText));
                continue;
            }
            if (cancellationToken.IsCancellationRequested)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped, "İşlem durduruldu; bu dosya taşınmadı."));
                continue;
            }
            string stage = "Kaynak ve hedef yolları doğrulanırken";
            try
            {
                if (duplicateSources.Contains(PathKey(item.SourcePath)) || duplicateDestinations.Contains(PathKey(item.DestinationPath)))
                    throw new MoveRejectedException("Plana yinelenen kaynak/hedef yolu dahil edilmiş. Önizlemeyi yeniden oluşturun.");
                var paths = ValidatePaths(request.SourceFolder, item);
                if (plannedSources.Contains(paths.Destination))
                    throw new MoveRejectedException("Hedef, onaylı plandaki başka bir kaynak dosyasının yolu. Zincirleme taşıma yapılmaz.");
                VerifySourceAttributes(paths.Source);
                EnsureDestinationAbsent(paths.Destination);
                stage = "Kaynak dosya ve fiziksel yollar doğrulanırken";
                using var operation = store.OpenVerifiedMove(paths.Source, paths.Destination,
                    LocalFolder(request.SourceFolder), item.SourceSnapshot!, cancellationToken);
                stage = "Hedef klasör hazırlanırken";
                operation.EnsureDestinationFolder(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                stage = "Son doğrulama veya taşıma sırasında";
                operation.Commit(cancellationToken);
                results.Add(new FileMoveItem(item, FileMoveStatus.Moved, "Dosya hedefe taşındı. Üzerine yazma yapılmadı."));
            }
            catch (MoveRejectedException ex)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped, ex.Message));
            }
            catch (OperationCanceledException)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped, "İşlem durduruldu; bu dosya taşınmadı."));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped,
                    "Kaynak/hedef veya önizleme doğrulaması geçerli değil. Yeniden önizleme oluşturun. " + ex.Message));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped, "Yol doğrulanamadı: " + ex.Message));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or CryptographicException)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Failed,
                    $"Taşıma tamamlanamadı. Aşama: {stage}.\n" + ex.Message));
            }
        }
        return new FileMoveResult(results, cancellationToken.IsCancellationRequested);
    }

    private (string Source, string Folder, string Destination) ValidatePaths(string sourceFolder, PreviewItem item)
    {
        string root = LocalFolder(sourceFolder);
        if (string.Equals(root, Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase))
            throw new MoveRejectedException("Disk kökü kaynak olarak kullanılamaz. Belirli bir klasör seçin.");
        if (!Path.IsPathFullyQualified(item.SourcePath)) throw new MoveRejectedException("Kaynak yolu tam bir yol değil.");
        string source = Path.GetFullPath(item.SourcePath);
        string folder = LocalFolder(item.TargetFolder);
        if (!PreviewPathService.IsInside(source, root)) throw new MoveRejectedException("Kaynak dosya seçilen klasörün dışında.");
        if (string.IsNullOrWhiteSpace(item.FileName) || item.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !string.Equals(Path.GetFileName(source), item.FileName, StringComparison.OrdinalIgnoreCase))
            throw new MoveRejectedException("Kaynak dosya adı önizleme ile uyuşmuyor.");
        // Klasör normalizasyonu dosya adının DOS aygıtı/son nokta gibi belirsizliklerini de reddeder.
        PreviewPathService.NormalizeFolder(source);
        string destination = Path.Combine(folder, item.FileName);
        if (!Path.IsPathFullyQualified(item.DestinationPath)
            || !string.Equals(destination, Path.GetFullPath(item.DestinationPath), StringComparison.OrdinalIgnoreCase))
            throw new MoveRejectedException("Hedef yolu onaylanan hedef klasör ve dosya adıyla uyuşmuyor.");
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new MoveRejectedException("Kaynak ve hedef aynı; dosya taşınmadı.");
        if (item.RuleId is null || item.RuleId == Guid.Empty || item.SourceSnapshot?.Identity is null)
            throw new MoveRejectedException("Önizlemede kaynak doğrulama bilgisi eksik. Yeniden önizleme oluşturun.");
        RejectProtectedPath(source);
        RejectProtectedPath(folder);
        if (string.Equals(folder, Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase))
            throw new MoveRejectedException("Disk kökü hedef klasör olarak kullanılamaz.");
        if (source.Contains('~') || folder.Contains('~') || root.Contains('~') || source.Length > 240 || destination.Length > 240)
            throw new MoveRejectedException("Kısa ad takma adları (~) ve 240 karakterden uzun yollar desteklenmiyor.");
        string sourceDrive = Path.GetPathRoot(source)!;
        string targetDrive = Path.GetPathRoot(destination)!;
        if (!string.Equals(sourceDrive, targetDrive, StringComparison.OrdinalIgnoreCase) || !store.IsLocalFixedDrive(sourceDrive))
            throw new MoveRejectedException("Aşama 4A yalnızca aynı yerel sabit disk içindeki taşımayı destekler. Ağ, çıkarılabilir veya farklı disk yolları reddedildi.");
        CheckFolderChain(root, requireExisting: true);
        CheckFolderChain(Path.GetDirectoryName(source)!, requireExisting: true);
        CheckFolderChain(folder, requireExisting: false);
        return (source, folder, destination);
    }

    private static string LocalFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new MoveRejectedException("Kaynak/hedef klasör belirtilmemiş.");
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw new MoveRejectedException("Ağ ve aygıt yollarında taşıma desteklenmiyor.");
        string folder = PreviewPathService.NormalizeFolder(path);
        if (folder.StartsWith(@"\\", StringComparison.Ordinal)) throw new MoveRejectedException("Ağ ve aygıt yollarında taşıma desteklenmiyor.");
        return folder;
    }

    private static void RejectProtectedPath(string path)
    {
        string[] protectedFolders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.GetFullPath(AppContext.BaseDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sift")
        ];
        foreach (string candidate in protectedFolders.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) || PreviewPathService.IsInside(path, folder))
                throw new MoveRejectedException("Windows, program veya Sift uygulama/veri klasörlerinde taşıma yapılmaz.");
        }
        if (path.Split(Path.DirectorySeparatorChar).Any(part => part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
            || part.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)))
            throw new MoveRejectedException("Sistem tarafından kullanılan hedef/kaynak klasör reddedildi.");
    }

    private void CheckFolderChain(string folder, bool requireExisting)
    {
        for (string? current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            var attributes = store.GetAttributes(current);
            if (attributes is null)
            {
                if (requireExisting) throw new MoveRejectedException("Kaynak/hedef klasör artık bulunamıyor.");
                continue;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                throw new MoveRejectedException("Klasör yolunda bağlantı, junction, mount point veya normal klasör olmayan bir girdi var.");
        }
    }

    private void VerifySourceAttributes(string source)
    {
        var attributes = store.GetAttributes(source);
        if (attributes is null) throw new MoveRejectedException("Kaynak dosya artık bulunamıyor.");
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.ReadOnly)) != 0)
            throw new MoveRejectedException("Kaynak normal, yazılabilir bir dosya değil; klasör/bağlantı/sistem/salt okunur dosya atlandı.");
    }

    private void EnsureDestinationAbsent(string destination)
    {
        if (store.GetAttributes(destination) is not null)
            throw new MoveRejectedException("Hedefte aynı isimli dosya veya klasör var. Üzerine yazılmadı.");
    }

    private static string PathKey(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return path; }
    }
    private static HashSet<string> Duplicates(IEnumerable<string> paths) => paths.Select(PathKey)
        .GroupBy(p => p, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private sealed class MoveRejectedException(string message) : Exception(message) { }
}
