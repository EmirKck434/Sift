using Sift.Data;
using Sift.Models;

namespace Sift.Services;

public sealed class FileUndoService
{
    private readonly IFileHistoryRepository history;
    private readonly FileMoveService moves;
    public FileUndoService(IFileHistoryRepository? history = null, IFileMoveStore? store = null)
    {
        this.history = history ?? new JsonFileHistoryRepository();
        moves = new FileMoveService(store, this.history);
    }

    public FileUndoResult Execute(IReadOnlyCollection<Guid> historyIds, bool isConfirmed, CancellationToken token = default)
    {
        var ids = historyIds.Distinct().ToArray();
        if (!isConfirmed || token.IsCancellationRequested)
            return new(ids.Select(id => new FileUndoItem(id, "", FileUndoStatus.Skipped, "Onay yok veya işlem durduruldu; hiçbir dosyaya dokunulmadı.")).ToArray());
        IFileHistorySession session;
        try { session = history.Open(); }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        { return new(ids.Select(id => new FileUndoItem(id, "", FileUndoStatus.Failed, "Geçmiş okunamadı; dosya değiştirilmedi. " + ex.Message)).ToArray()); }
        using var lease = session;
        var results = new List<FileUndoItem>();
        bool stop = false;
        foreach (Guid id in ids)
        {
            var entry = session.Entries.SingleOrDefault(e => e.Id == id);
            if (stop || token.IsCancellationRequested || entry?.State != FileHistoryState.Moved || entry.After is null
                || !JsonFileHistoryRepository.IsValid(entry))
            {
                results.Add(new(id, entry?.FileName ?? "", FileUndoStatus.Skipped,
                    "Kayıt doğrulanmış bir taşıma değil, zaten geri alınmış veya işlem durdurulmuş. Dosya değiştirilmedi."));
                continue;
            }
            var outcome = moves.UndoOne(entry, session, token);
            results.Add(outcome.Result);
            stop = outcome.Stop;
        }
        return new(results);
    }
}
