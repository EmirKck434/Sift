namespace Sift.Models;

public enum FileMoveStatus { Moved, Skipped, Failed }

public sealed record FileMoveRequest(string SourceFolder, IReadOnlyList<PreviewItem> Items, bool IsPreviewCurrent, bool IsConfirmed,
    MoveOrigin Origin = MoveOrigin.Manual, AutomaticMoveAuthorization? AutomaticAuthorization = null);

public sealed record FileMoveItem(PreviewItem Plan, FileMoveStatus Status, string Detail, Guid? HistoryId = null)
{
    public string FileName => Plan.FileName;
    public string CurrentLocation => Plan.CurrentLocation;
    public string RuleName => Plan.RuleName;
    public string TargetFolder => Plan.TargetFolder;
    public string StatusText => Status switch
    {
        FileMoveStatus.Moved => UiText.Moved,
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
}
