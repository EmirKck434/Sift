namespace Sift.Models;

public enum FileMoveStatus { Moved, Skipped, Failed }
// Transient operation results only; not part of the history JSON schema.
public enum FileMoveCompletion { Unknown, Verified, VerificationIncomplete, HistoryIncomplete }

public sealed record FileMoveRequest(string SourceFolder, IReadOnlyList<PreviewItem> Items, bool IsPreviewCurrent, bool IsConfirmed,
    MoveOrigin Origin = MoveOrigin.Manual, AutomaticMoveAuthorization? AutomaticAuthorization = null);

public sealed record FileMoveItem(PreviewItem Plan, FileMoveStatus Status, string Detail, Guid? HistoryId = null,
    FileMoveCompletion Completion = FileMoveCompletion.Unknown)
{
    public bool IsCompletionIncomplete => Status == FileMoveStatus.Moved && Completion != FileMoveCompletion.Verified;
    public string FileName => Plan.FileName;
    public string CurrentLocation => Plan.CurrentLocation;
    public string RuleName => Plan.RuleName;
    public string TargetFolder => Plan.TargetFolder;
    public string StatusText => Status switch
    {
        FileMoveStatus.Moved => Completion switch
        {
            FileMoveCompletion.Verified => UiText.Moved,
            FileMoveCompletion.VerificationIncomplete => "Moved — verification incomplete",
            FileMoveCompletion.HistoryIncomplete => "Moved — history incomplete",
            _ => "Moved — completion uncertain"
        },
        FileMoveStatus.Failed => UiText.Failed,
        _ => UiText.Skipped
    };
}

public sealed record FileMoveResult(IReadOnlyList<FileMoveItem> Items, bool WasCancelled = false,
    FileMoveStopReason StopReason = FileMoveStopReason.None)
{
    public int MovedCount => Items.Count(i => i.Status == FileMoveStatus.Moved);
    public int SkippedCount => Items.Count(i => i.Status == FileMoveStatus.Skipped);
    public int FailedCount => Items.Count(i => i.Status == FileMoveStatus.Failed);
    public int VerifiedCount => Items.Count(i => i.Status == FileMoveStatus.Moved && i.Completion == FileMoveCompletion.Verified);
    public int IncompleteCount => Items.Count(i => i.IsCompletionIncomplete);
}
