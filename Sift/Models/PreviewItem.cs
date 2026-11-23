namespace Sift.Models;

public enum PreviewStatus { Planned, NoMatch, Conflict, Skipped }

public sealed record PreviewItem
{
    public required string FileName { get; init; }
    public required string SourcePath { get; init; }
    public string CurrentLocation => Path.GetDirectoryName(SourcePath) ?? "";
    public Guid? RuleId { get; init; }
    public string RuleName { get; init; } = "";
    public string TargetFolder { get; init; } = "";
    public string DestinationPath { get; init; } = "";
    public FileSnapshot? SourceSnapshot { get; init; }
    public PreviewStatus Status { get; init; }
    public string Detail { get; init; } = "";
    public string StatusText => Status switch
    {
        PreviewStatus.Planned => "To Move (Preview Only)",
        PreviewStatus.NoMatch => UiText.NoMatch,
        PreviewStatus.Conflict => UiText.Conflict,
        _ => UiText.Skipped
    };
}

public sealed record PreviewResult(IReadOnlyList<PreviewItem> Items, int UnreadableItems, string Notice = "")
{
    public int TotalCount => Items.Count;
    public int MatchedCount => Items.Count(i => i.RuleId.HasValue);
    public int ConflictCount => Items.Count(i => i.Status == PreviewStatus.Conflict);
    public int UnmatchedCount => Items.Count(i => i.Status == PreviewStatus.NoMatch);
    public int SkippedCount => Items.Count(i => i.Status == PreviewStatus.Skipped);
}
