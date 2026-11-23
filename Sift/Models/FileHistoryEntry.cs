namespace Sift.Models;

public enum FileHistoryState { MovePending, Moved, MoveFailed, UndoPending, Undone, NeedsReview }

public sealed record FileHistoryEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid BatchId { get; init; }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; init; } = DateTime.UtcNow;
    public required string SourceFolder { get; init; }
    public required string OriginalPath { get; init; }
    public required string MovedPath { get; init; }
    public required string FileName { get; init; }
    public Guid RuleId { get; init; }
    public string RuleName { get; init; } = "";
    public MoveOrigin Origin { get; init; } = MoveOrigin.Manual;
    public Guid? AutomaticSessionId { get; init; }
    public string OriginText => Origin == MoveOrigin.Automatic ? UiText.Automatic : UiText.Manual;
    public required FileSnapshot Before { get; init; }
    public FileSnapshot? After { get; init; }
    public FileHistoryState State { get; init; }
    public string Detail { get; init; } = "";
    public string StatusText => State switch
    {
        FileHistoryState.Moved => "Moved • Verification required for Undo",
        FileHistoryState.Undone => UiText.Undone,
        FileHistoryState.MoveFailed => "Move Incomplete",
        FileHistoryState.MovePending => "Move Record Incomplete",
        FileHistoryState.UndoPending => "Undo Record Incomplete",
        _ => "Uncertain • Undo Disabled"
    };
}

public enum FileUndoStatus { Undone, Skipped, Failed }
public sealed record FileUndoItem(Guid HistoryId, string FileName, FileUndoStatus Status, string Detail);
public sealed record FileUndoResult(IReadOnlyList<FileUndoItem> Items)
{
    public int UndoneCount => Items.Count(i => i.Status == FileUndoStatus.Undone);
    public int SkippedCount => Items.Count(i => i.Status == FileUndoStatus.Skipped);
    public int FailedCount => Items.Count(i => i.Status == FileUndoStatus.Failed);
}
