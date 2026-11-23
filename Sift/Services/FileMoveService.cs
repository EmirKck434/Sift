using System.Security;
using System.Security.Cryptography;
using Sift.Models;
using Sift.Data;
using System.Text.Json;

namespace Sift.Services;

public sealed class FileMoveService
{
    private readonly IFileMoveStore store;
    private readonly FileOperationCoordinator coordinator;
    public IFileHistoryRepository History { get; }
    public FileMoveService(IFileMoveStore? store = null, IFileHistoryRepository? history = null,
        FileOperationCoordinator? coordinator = null)
    {
        this.store = store ?? new FileMoveStore();
        History = history ?? new JsonFileHistoryRepository();
        this.coordinator = coordinator ?? FileOperationCoordinator.Shared;
    }

    public FileMoveResult Execute(FileMoveRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Items);
        // Çağıran UI onayı/güncelliği sağlar; servis diski ayrıca yeniden kontrol eder.
        var plan = request.Items.ToArray();
        if (!request.IsConfirmed || !request.IsPreviewCurrent)
            return new FileMoveResult(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped,
                !request.IsConfirmed ? "Kullanıcı onayı yok; işlem yapılmadı." : "Önizleme güncel değil; işlem yapılmadı.")).ToArray());

        if (!Enum.IsDefined(request.Origin) || (request.Origin == MoveOrigin.Manual && request.AutomaticAuthorization is not null)
            || (request.Origin == MoveOrigin.Automatic && request.AutomaticAuthorization is null))
            return new(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped, "Geçerli işlem/otomatik oturum onayı yok.")).ToArray());
        if (cancellationToken.IsCancellationRequested)
            return new(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped, "İşlem durduruldu.")).ToArray(), true);
        if (request.Origin == MoveOrigin.Manual) coordinator.StopAutomatic();
        IDisposable operationLease;
        try { operationLease = coordinator.Enter(cancellationToken); }
        catch (OperationCanceledException)
        { return new(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped, "İşlem sırası beklenirken durduruldu.")).ToArray(), true); }
        using var coordinatedOperation = operationLease;
        if (request.Origin == MoveOrigin.Manual) coordinator.StopAutomatic();
        try { request.AutomaticAuthorization?.Claim(request.SourceFolder, plan); }
        catch (OperationCanceledException ex)
        { return new(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped, ex.Message)).ToArray(), true); }

        var candidates = plan.Where(p => p.Status == PreviewStatus.Planned).ToList();
        if (cancellationToken.IsCancellationRequested || candidates.Count == 0)
            return new FileMoveResult(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped,
                "İşlem durduruldu veya taşımaya uygun dosya yok.")).ToArray(), cancellationToken.IsCancellationRequested);
        IFileHistorySession session;
        try { session = History.Open(); }
        catch (Exception ex) when (IsHistoryError(ex))
        {
            return new FileMoveResult(plan.Select(p => new FileMoveItem(p,
                p.Status == PreviewStatus.Planned ? FileMoveStatus.Failed : FileMoveStatus.Skipped,
                "Geçmiş okunamadı/kilitlenemedi. Hiçbir dosya taşınmadı; mevcut geçmiş korunuyor. " + ex.Message)).ToArray(), StopReason: FileMoveStopReason.HistoryUnavailable);
        }
        using var historyLease = session;
        Guid batchId = Guid.NewGuid();
        bool historyBlocked = false;
        FileMoveStopReason stopReason = FileMoveStopReason.None;
        bool authorizationCancelled = false;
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
            if (historyBlocked || cancellationToken.IsCancellationRequested)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped,
                    historyBlocked ? "Geçmiş doğrulanamadığı/yazılamadığı için kalan taşıma durduruldu." : "İşlem durduruldu; bu dosya taşınmadı."));
                continue;
            }
            string stage = "Kaynak ve hedef yolları doğrulanırken";
            FileHistoryEntry? entry = null;
            IVerifiedFileMove? active = null;
            bool writingHistory = false;
            try
            {
                if (duplicateSources.Contains(PathKey(item.SourcePath)) || duplicateDestinations.Contains(PathKey(item.DestinationPath)))
                    throw new MoveRejectedException("Plana yinelenen kaynak/hedef yolu dahil edilmiş. Önizlemeyi yeniden oluşturun.");
                request.AutomaticAuthorization?.Validate();
                var paths = ValidatePaths(request.SourceFolder, item);
                if (plannedSources.Contains(paths.Destination))
                    throw new MoveRejectedException("Hedef, onaylı plandaki başka bir kaynak dosyasının yolu. Zincirleme taşıma yapılmaz.");
                VerifySourceAttributes(paths.Source);
                EnsureDestinationAbsent(paths.Destination);
                stage = "Kaynak dosya ve fiziksel yollar doğrulanırken";
                using var operation = store.OpenVerifiedMove(paths.Source, paths.Destination,
                    LocalFolder(request.SourceFolder), item.SourceSnapshot!, cancellationToken);
                active = operation;
                entry = new FileHistoryEntry
                {
                    BatchId = batchId, SourceFolder = LocalFolder(request.SourceFolder), OriginalPath = paths.Source,
                    MovedPath = paths.Destination, FileName = item.FileName, RuleId = item.RuleId!.Value,
                    RuleName = item.RuleName, Before = item.SourceSnapshot!, State = FileHistoryState.MovePending,
                    Origin = request.Origin, AutomaticSessionId = request.AutomaticAuthorization?.SessionId,
                    Detail = "Doğrulandı; taşıma niyeti kaydedildi. Henüz tamamlanma doğrulanmadı."
                };
                writingHistory = true;
                session.Save(entry); // Kalıcı kayıt başarısızsa rename'e ulaşılamaz.
                writingHistory = false;
                stage = "Hedef klasör hazırlanırken";
                operation.EnsureDestinationFolder(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                stage = "Son doğrulama veya taşıma sırasında";
                operation.Commit(cancellationToken, request.AutomaticAuthorization is { } authorization ? authorization.Validate : null);
                var after = operation.CaptureCommittedSnapshot();
                if (!SameObjectAndContents(entry.Before, after))
                    throw new IOException("Taşıma sonrası dosya kimliği/içeriği ilk kayıtla uyuşmuyor.");
                writingHistory = true;
                session.Save(entry with { After = after, State = FileHistoryState.Moved, UpdatedUtc = DateTime.UtcNow,
                    Detail = "Dosya hedefe taşındı; kimlik ve içerik açık tanıtıcıdan doğrulandı." });
                writingHistory = false;
                results.Add(new FileMoveItem(item, FileMoveStatus.Moved, "Dosya hedefe taşındı. Üzerine yazma yapılmadı; geçmiş kaydedildi.", entry.Id));
            }
            catch (Exception ex) when (active?.IsCommitted == true)
            {
                historyBlocked = true;
                stopReason = FileMoveStopReason.VerificationIncomplete;
                results.Add(new FileMoveItem(item, FileMoveStatus.Moved,
                    "Dosya gerçekten taşındı; son doğrulama/geçmiş tamamlanamadı. Otomatik Undo kapalı; geçmişi yeniden yükleyin. " + ex.Message, entry?.Id));
            }
            catch (Exception ex) when (writingHistory && IsHistoryError(ex))
            {
                historyBlocked = true;
                stopReason = FileMoveStopReason.HistoryWriteFailed;
                results.Add(new FileMoveItem(item, FileMoveStatus.Failed,
                    "Taşıma öncesi geçmiş kaydı yazılamadı; bu dosya taşınmadı. " + ex.Message));
            }
            catch (MoveRejectedException ex)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped, ex.Message));
            }
            catch (OperationCanceledException)
            {
                authorizationCancelled = true;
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
            catch (Exception ex) when (IsHistoryError(ex))
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Failed,
                    $"Taşıma tamamlanamadı. Aşama: {stage}.\n" + ex.Message));
            }
            if (entry is not null && results[^1].Status != FileMoveStatus.Moved && !historyBlocked)
            {
                try { session.Save(entry with { State = FileHistoryState.MoveFailed, UpdatedUtc = DateTime.UtcNow, Detail = results[^1].Detail }); }
                catch (Exception ex) when (IsHistoryError(ex))
                {
                    historyBlocked = true;
                    stopReason = FileMoveStopReason.HistoryWriteFailed;
                    results[^1] = results[^1] with { Detail = results[^1].Detail + " Geçmiş durumu tamamlanamadı: " + ex.Message };
                }
            }
        }
        return new FileMoveResult(results, cancellationToken.IsCancellationRequested || authorizationCancelled, stopReason);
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

    internal static void RejectProtectedPath(string path)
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

    internal static bool IsHistoryError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or SecurityException or JsonException or ArgumentException or NotSupportedException or CryptographicException;

    internal static bool SameObjectAndContents(FileSnapshot before, FileSnapshot after)
        => before.Identity is not null && after.Identity is not null
            && before == (after with { Identity = after.Identity with { PhysicalPath = before.Identity.PhysicalPath } });

    internal (FileUndoItem Result, bool Stop) UndoOne(FileHistoryEntry entry, IFileHistorySession session, CancellationToken token)
    {
        IVerifiedFileMove? active = null;
        bool writingHistory = false;
        try
        {
            token.ThrowIfCancellationRequested();
            var plan = new PreviewItem
            {
                FileName = entry.FileName, SourcePath = entry.MovedPath, DestinationPath = entry.OriginalPath,
                TargetFolder = Path.GetDirectoryName(entry.OriginalPath)!, SourceSnapshot = entry.After,
                RuleId = entry.RuleId, RuleName = entry.RuleName, Status = PreviewStatus.Planned
            };
            var paths = ValidatePaths(Path.GetDirectoryName(entry.MovedPath)!, plan);
            if (store.GetAttributes(paths.Folder) is null)
                throw new MoveRejectedException("Eski üst klasör bulunamıyor. Güvenli geri alma yapılmadı; klasör otomatik oluşturulmadı.");
            CheckFolderChain(paths.Folder, requireExisting: true); // Eski klasör otomatik yeniden oluşturulmaz.
            VerifySourceAttributes(paths.Source);
            EnsureDestinationAbsent(paths.Destination);
            using var operation = store.OpenVerifiedMove(paths.Source, paths.Destination,
                Path.GetDirectoryName(paths.Source)!, entry.After!, token);
            active = operation;
            operation.RequireDestinationPhysicalPath(entry.Before.Identity!.PhysicalPath);
            writingHistory = true;
            session.Save(entry with { State = FileHistoryState.UndoPending, UpdatedUtc = DateTime.UtcNow,
                Detail = "Geri alma niyeti kaydedildi; tamamlanma henüz doğrulanmadı." });
            writingHistory = false;
            token.ThrowIfCancellationRequested();
            operation.Commit(token);
            var restored = operation.CaptureCommittedSnapshot();
            if (restored != entry.Before) throw new IOException("Geri alma sonrası ilk dosya snapshot'ı doğrulanamadı.");
            writingHistory = true;
            session.Save(entry with { State = FileHistoryState.Undone, UpdatedUtc = DateTime.UtcNow, Detail = "Dosya eski konumuna geri alındı ve doğrulandı." });
            return (new(entry.Id, entry.FileName, FileUndoStatus.Undone, "Eski konuma geri alındı; üzerine yazılmadı."), false);
        }
        catch (Exception ex) when (active?.IsCommitted == true)
        {
            return (new(entry.Id, entry.FileName, FileUndoStatus.Undone,
                "Dosya geri taşındı; son doğrulama/geçmiş tamamlanamadı. Yeniden yükleyip konumları kontrol edin. " + ex.Message), true);
        }
        catch (Exception ex) when (ex is MoveRejectedException or OperationCanceledException || IsHistoryError(ex))
        {
            var status = writingHistory || ex is IOException and not FileNotFoundException and not DirectoryNotFoundException
                ? FileUndoStatus.Failed : FileUndoStatus.Skipped;
            string detail = "Geri alınmadı. " + ex.Message;
            if (!writingHistory)
            {
                try { session.Save(entry with { UpdatedUtc = DateTime.UtcNow, Detail = detail }); }
                catch (Exception error) when (IsHistoryError(error))
                { return (new(entry.Id, entry.FileName, status, detail + " Geçmiş güncellenemedi: " + error.Message), true); }
            }
            return (new(entry.Id, entry.FileName, status, detail), writingHistory);
        }
    }
}
