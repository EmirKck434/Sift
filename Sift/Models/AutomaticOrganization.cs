using Sift.Services;

namespace Sift.Models;

public enum MoveOrigin { Manual, Automatic }
public enum FileMoveStopReason { None, HistoryUnavailable, HistoryWriteFailed, VerificationIncomplete }
public enum AutomaticState { Stopped, Starting, Watching, Stopping, Faulted }

public sealed record WatchOptions
{
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan RescanInterval { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan QuietPeriod { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan SnapshotInterval { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromMinutes(5);
    public int MaximumFiles { get; init; } = 10000;

    internal void Validate()
    {
        if (PollInterval < TimeSpan.FromSeconds(1) || RescanInterval < PollInterval
            || QuietPeriod < TimeSpan.FromSeconds(5) || SnapshotInterval < TimeSpan.FromSeconds(2)
            || ReadyTimeout < QuietPeriod + SnapshotInterval || MaximumFiles is < 1 or > 50000)
            throw new ArgumentException("Monitoring intervals or file limits are outside the safe range.");
    }
}

public sealed record FileObservation(string Path, FileIdentity Identity, long Length,
    DateTime LastWriteUtc, DateTime CreatedUtc, FileAttributes Attributes, string? ObservationError = null)
{
    public string IdentityKey => Identity.FileId == 0 ? "unverified:" + Path.ToUpperInvariant()
        : $"{WindowsFileSafety.Volume(Identity.PhysicalPath)}|{Identity.VolumeSerial}|{Identity.FileId}";
    public string Key => IdentityKey + "|" + CreatedUtc.Ticks;
    public string Signature => $"{Path}|{Length}|{LastWriteUtc.Ticks}|{(int)Attributes}|{Identity.LinkCount}";
}

public sealed record WatchDirectoryIdentity(string PhysicalPath, uint VolumeSerial, ulong FileId);
public sealed record WatchSignals(bool Changed, bool Overflow, Exception? FatalError);
public sealed record AutomaticEvent(DateTime Time, string FileName, string Status, string Detail);
public sealed record AutomaticProgress(long Revision, AutomaticState State, string Folder, bool IsMovingFile,
    int Pending, int Moved, int Skipped, string Message, IReadOnlyList<AutomaticEvent> Events);

// Yalnızca servis etkin kullanıcı onayına bağlı oturumdan üretir. Bir plan tek kez kullanılabilir.
public sealed class AutomaticMoveAuthorization
{
    private readonly PreviewItem approved;
    private readonly Func<bool> stillCurrent;
    private readonly CancellationToken token;
    private int claimed;
    internal Guid SessionId { get; }
    internal string Folder { get; }

    internal AutomaticMoveAuthorization(Guid sessionId, string folder, PreviewItem approved,
        Func<bool> stillCurrent, CancellationToken token)
    {
        SessionId = sessionId; Folder = folder; this.approved = approved;
        this.stillCurrent = stillCurrent; this.token = token;
    }

    internal void Claim(string folder, IReadOnlyList<PreviewItem> items)
    {
        if (Interlocked.Exchange(ref claimed, 1) != 0 || SessionId == Guid.Empty
            || !folder.Equals(Folder, StringComparison.OrdinalIgnoreCase) || items.Count != 1 || items[0] != approved)
            throw new OperationCanceledException("Auto Organize authorization is not valid for this plan.");
        Validate();
    }

    internal void Validate()
    {
        token.ThrowIfCancellationRequested();
        if (!stillCurrent()) throw new OperationCanceledException("The monitoring session, source or rules have changed. The automatic move was rejected.");
    }
}
