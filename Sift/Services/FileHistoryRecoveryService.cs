using Sift.Data;
using Sift.Models;

namespace Sift.Services;

// Yalnızca kayıt durumu uzlaştırılır. Açılışta hiçbir kullanıcı dosyası taşınmaz.
public sealed class FileHistoryRecoveryService
{
    private readonly IFileMoveStore store;
    private readonly Func<string, FileSnapshot> capture;
    public FileHistoryRecoveryService(IFileMoveStore? store = null, Func<string, FileSnapshot>? capture = null)
    {
        this.store = store ?? new FileMoveStore();
        this.capture = capture ?? (path => new FileSnapshotService().Capture(path));
    }

    public void Inspect(IFileHistorySession session)
    {
        foreach (var entry in session.Entries.Where(e => e.State is FileHistoryState.MovePending or FileHistoryState.UndoPending).ToArray())
        {
            FileHistoryState state = FileHistoryState.NeedsReview;
            string detail;
            try
            {
                bool originalPresent = store.GetAttributes(entry.OriginalPath) is not null;
                bool movedPresent = store.GetAttributes(entry.MovedPath) is not null;
                bool originalMatches = originalPresent && capture(entry.OriginalPath) == entry.Before;
                bool movedMatches = movedPresent && entry.After is not null && capture(entry.MovedPath) == entry.After;
                if (entry.State == FileHistoryState.UndoPending && originalMatches && !movedPresent)
                {
                    state = FileHistoryState.Undone;
                    detail = "Yarım geri alma: dosya ilk konumunda kimlik/içerik ile doğrulandı. Kayıt tamamlandı; dosya taşınmadı.";
                }
                else if (entry.State == FileHistoryState.UndoPending && movedMatches && !originalPresent)
                {
                    state = FileHistoryState.Moved;
                    detail = "Yarım geri alma: dosya taşındığı konumda değişmeden doğrulandı. Yeniden geri alma yalnızca yeni açık onayla mümkündür.";
                }
                else
                    detail = $"Yarım işlem güvenilir biçimde tamamlanmış sayılamadı. Eski konum mevcut: {originalPresent}; taşınan konum mevcut: {movedPresent}; ilk snapshot eşleşiyor: {originalMatches}; son snapshot eşleşiyor: {movedMatches}. Otomatik Undo kapalı.";
            }
            catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
            { detail = "Yarım işlemin gerçek konumu/kimliği doğrulanamadı. Otomatik Undo kapalı. " + ex.Message; }
            session.Save(entry with { State = state, UpdatedUtc = DateTime.UtcNow, Detail = detail });
        }
    }
}
