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
    public string OriginText => Origin == MoveOrigin.Automatic ? "Otomatik" : "Manuel";
    public required FileSnapshot Before { get; init; }
    public FileSnapshot? After { get; init; }
    public FileHistoryState State { get; init; }
    public string Detail { get; init; } = "";
    public string StatusText => State switch
    {
        FileHistoryState.Moved => "Taşındı • geri alma için doğrulanacak",
        FileHistoryState.Undone => "Geri alındı",
        FileHistoryState.MoveFailed => "Taşıma tamamlanmadı",
        FileHistoryState.MovePending => "Taşıma kaydı tamamlanmamış",
        FileHistoryState.UndoPending => "Geri alma kaydı tamamlanmamış",
        _ => "Belirsiz • geri alma kapalı"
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
