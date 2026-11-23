using Sift.Data;
using Sift.Models;

namespace Sift.Services;

public sealed class FileUndoService
{
    private readonly IFileHistoryRepository history;
    private readonly FileMoveService moves;
    private readonly FileOperationCoordinator coordinator;
    public FileUndoService(IFileHistoryRepository? history = null, IFileMoveStore? store = null, FileOperationCoordinator? coordinator = null)
    {
        this.history = history ?? new JsonFileHistoryRepository();
        this.coordinator = coordinator ?? FileOperationCoordinator.Shared;
        moves = new FileMoveService(store, this.history, this.coordinator);
    }

    public FileUndoResult Execute(IReadOnlyCollection<Guid> historyIds, bool isConfirmed, CancellationToken token = default)
    {
        var ids = historyIds.Distinct().ToArray();
        if (!isConfirmed || token.IsCancellationRequested)
            return new(ids.Select(id => new FileUndoItem(id, "", FileUndoStatus.Skipped, "Confirmation was not given or the operation was stopped. No files were changed.")).ToArray());
        coordinator.StopAutomatic();
        IDisposable operationLease;
        try { operationLease = coordinator.Enter(token); }
        catch (OperationCanceledException)
        { return new(ids.Select(id => new FileUndoItem(id, "", FileUndoStatus.Skipped, "Stopped while waiting for another file operation.")).ToArray()); }
        using var coordinatedOperation = operationLease;
        coordinator.StopAutomatic();
        IFileHistorySession session;
        try { session = history.Open(); }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        { return new(ids.Select(id => new FileUndoItem(id, "", FileUndoStatus.Failed, "Unable to read history. The file was not changed. " + ex.Message)).ToArray()); }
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
                    "This is not a verified move, it has already been undone, or the operation was stopped. The file was not changed."));
                continue;
            }
            var outcome = moves.UndoOne(entry, session, token);
            results.Add(outcome.Result);
            stop = outcome.Stop;
        }
        return new(results);
    }
}
