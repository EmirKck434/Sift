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
                    detail = "Interrupted Undo: the file's identity and contents were verified at its original location. The record was completed; the file was not moved.";
                }
                else if (entry.State == FileHistoryState.UndoPending && movedMatches && !originalPresent)
                {
                    state = FileHistoryState.Moved;
                    detail = "Interrupted Undo: the file was verified unchanged at its moved location. Undo requires fresh confirmation.";
                }
                else
                    detail = $"The interrupted operation could not be confirmed as complete. Original location present: {originalPresent}; moved location present: {movedPresent}; original snapshot matches: {originalMatches}; final snapshot matches: {movedMatches}. Automatic Undo is disabled.";
            }
            catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
            { detail = "The file's actual location or identity could not be verified after an interrupted operation. Automatic Undo is disabled. " + ex.Message; }
            session.Save(entry with { State = state, UpdatedUtc = DateTime.UtcNow, Detail = detail });
        }
    }
}
