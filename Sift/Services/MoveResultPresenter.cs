using Sift.Models;

namespace Sift.Services;

public sealed record MoveResultPresentation(string Counts, string Message, string UndoNotice, bool HasWarning,
    FileMoveItem? AttentionItem);

// Pure presentation logic shared by Preview and isolated regression checks.
public static class MoveResultPresenter
{
    public static MoveResultPresentation Create(FileMoveResult result)
    {
        bool warning = result.IncompleteCount > 0 || result.StopReason != FileMoveStopReason.None || result.FailedCount > 0;
        string counts = $"Moved: {result.MovedCount:N0} • Verified and finalized: {result.VerifiedCount:N0}"
            + $" • Completion uncertain: {result.IncompleteCount:N0} • Skipped: {result.SkippedCount:N0} • Failed: {result.FailedCount:N0}";
        string message = result.IncompleteCount > 0
            ? "Warning: files moved, but final verification, history saving or operation cleanup was not confirmed. Review the highlighted result before taking further action."
            : result.StopReason != FileMoveStopReason.None
                ? "Warning: the operation stopped because history or completion verification could not be trusted. Review Last Move Results."
                : result.FailedCount > 0
                    ? "Warning: some files could not be moved. Review Last Move Results."
                    : result.WasCancelled
                        ? "Stopped. Completed moves have not been undone. Review Last Move Results."
                        : result.MovedCount > 0
                            ? "Move complete. Moved files were verified and history was saved. Generate a new preview before moving more files."
                            : "No files were moved. Review Last Move Results.";
        if (result.WasCancelled && warning) message += " Stop was requested; completed moves have not been undone.";
        string undo = result.IncompleteCount > 0 || result.StopReason != FileMoveStopReason.None
            ? "Undo availability is not confirmed for incomplete operations. Open History / Undo for review."
            : "Undo requires History / Undo to recheck the file and its history record.";
        var attention = result.Items.FirstOrDefault(i => i.IsCompletionIncomplete)
            ?? result.Items.FirstOrDefault(i => i.Status == FileMoveStatus.Failed)
            ?? result.Items.FirstOrDefault();
        return new(counts, message, undo, warning, attention);
    }
}
