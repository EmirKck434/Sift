using Sift.Models;

namespace Sift.Services;

public enum ReadinessStatus { Waiting, Ready, Rejected, TimedOut }
public sealed record ReadinessResult(ReadinessStatus Status, string Detail, FileSnapshot? Snapshot = null);

public sealed class FileReadinessService
{
    private static readonly HashSet<string> TemporaryExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".crdownload", ".part", ".partial", ".tmp", ".temp", ".download", ".filepart" };
    private readonly WatchOptions options;
    private readonly TimeProvider clock;
    private readonly Func<string, CancellationToken, FileSnapshot> capture;

    public sealed class Candidate
    {
        internal Candidate(FileObservation observation, long now)
        { Observation = observation; FirstSeen = StableSince = now; }
        public FileObservation Observation { get; internal set; }
        internal long FirstSeen;
        internal long StableSince;
        internal int Observations;
        internal FileSnapshot? FirstSnapshot;
        internal long SnapshotAt;
        internal string LastMessage = "";
    }

    public Candidate CreateCandidate(FileObservation observation) => new(observation, clock.GetTimestamp());

    internal void RestartChecks(Candidate candidate, FileObservation observation)
    {
        candidate.Observation = observation;
        candidate.StableSince = clock.GetTimestamp();
        candidate.Observations = 0;
        candidate.FirstSnapshot = null; // İlk görülme zamanı korunur; süre sonsuza uzamaz.
    }

    public FileReadinessService(WatchOptions? options = null, TimeProvider? clock = null,
        Func<string, CancellationToken, FileSnapshot>? capture = null)
    {
        this.options = options ?? new();
        this.options.Validate();
        this.clock = clock ?? TimeProvider.System;
        this.capture = capture ?? new FileSnapshotService().CaptureExclusive;
    }

    public ReadinessResult Check(Candidate candidate, FileObservation current, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var now = clock.GetTimestamp();
        if (clock.GetElapsedTime(candidate.FirstSeen, now) >= options.ReadyTimeout)
            return new(ReadinessStatus.TimedOut, "Timed out waiting for the file. It was left unchanged. Use a manual preview if needed.");
        if (current.ObservationError is not null || current.Identity.FileId == 0)
        {
            RestartChecks(candidate, current);
            return new(ReadinessStatus.Waiting, "File metadata or identity cannot be read yet. " + current.ObservationError);
        }
        if ((current.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly)) != 0
            || current.Identity.LinkCount != 1)
            return new(ReadinessStatus.Rejected, "Skipped a link, hard link, hidden, system, read-only or non-regular file.");
        if (candidate.Observation.Key != current.Key || candidate.Observation.Signature != current.Signature)
        {
            candidate.Observation = current;
            candidate.StableSince = now;
            candidate.Observations = 0;
            candidate.FirstSnapshot = null;
        }
        candidate.Observations++;
        if (TemporaryExtensions.Contains(Path.GetExtension(current.Path)))
            return new(ReadinessStatus.Waiting, "Temporary download file. Waiting for its final name.");
        if (candidate.Observations < 3 || clock.GetElapsedTime(candidate.StableSince, now) < options.QuietPeriod)
            return new(ReadinessStatus.Waiting, "Waiting for the file size and last write time to stabilize.");
        if (candidate.FirstSnapshot is not null && clock.GetElapsedTime(candidate.SnapshotAt, now) < options.SnapshotInterval)
            return new(ReadinessStatus.Waiting, "Waiting for the second content and identity check.");
        try
        {
            var snapshot = capture(current.Path, token);
            if (snapshot.Identity != current.Identity || snapshot.Length != current.Length || snapshot.LastWriteTimeUtc != current.LastWriteUtc
                || snapshot.CreationTimeUtc != current.CreatedUtc || snapshot.Attributes != current.Attributes)
                throw new IOException("The file changed after it was observed.");
            if (candidate.FirstSnapshot is not null && candidate.FirstSnapshot == snapshot)
                return new(ReadinessStatus.Ready, "File stability and two separate exclusive-access snapshots were verified.", snapshot);
            candidate.FirstSnapshot = snapshot;
            candidate.SnapshotAt = now;
            return new(ReadinessStatus.Waiting, "Initial content hash captured. Waiting for a second verification.");
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        {
            candidate.FirstSnapshot = null;
            candidate.StableSince = now;
            candidate.Observations = 0;
            return new(ReadinessStatus.Waiting, "The file cannot be read exclusively yet or is still changing. " + ex.Message);
        }
    }
}
