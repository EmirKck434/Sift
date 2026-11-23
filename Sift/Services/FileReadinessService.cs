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
            return new(ReadinessStatus.TimedOut, "Bekleme süresi doldu. Dosyaya dokunulmadı; gerekirse manuel önizleme kullanın.");
        if (current.ObservationError is not null || current.Identity.FileId == 0)
        {
            RestartChecks(candidate, current);
            return new(ReadinessStatus.Waiting, "Dosya metadata'sı/kimliği henüz okunamıyor. " + current.ObservationError);
        }
        if ((current.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly)) != 0
            || current.Identity.LinkCount != 1)
            return new(ReadinessStatus.Rejected, "Bağlantı, hard link, gizli/sistem/salt okunur veya normal olmayan dosya atlandı.");
        if (candidate.Observation.Key != current.Key || candidate.Observation.Signature != current.Signature)
        {
            candidate.Observation = current;
            candidate.StableSince = now;
            candidate.Observations = 0;
            candidate.FirstSnapshot = null;
        }
        candidate.Observations++;
        if (TemporaryExtensions.Contains(Path.GetExtension(current.Path)))
            return new(ReadinessStatus.Waiting, "Geçici indirme dosyası; son adına dönüşmesi bekleniyor.");
        if (candidate.Observations < 3 || clock.GetElapsedTime(candidate.StableSince, now) < options.QuietPeriod)
            return new(ReadinessStatus.Waiting, "Dosyanın boyutu ve yazılma zamanı kararlı hâle gelmesi bekleniyor.");
        if (candidate.FirstSnapshot is not null && clock.GetElapsedTime(candidate.SnapshotAt, now) < options.SnapshotInterval)
            return new(ReadinessStatus.Waiting, "İkinci içerik ve kimlik doğrulaması bekleniyor.");
        try
        {
            var snapshot = capture(current.Path, token);
            if (snapshot.Identity != current.Identity || snapshot.Length != current.Length || snapshot.LastWriteTimeUtc != current.LastWriteUtc
                || snapshot.CreationTimeUtc != current.CreatedUtc || snapshot.Attributes != current.Attributes)
                throw new IOException("Dosya gözlemden sonra değişti.");
            if (candidate.FirstSnapshot is not null && candidate.FirstSnapshot == snapshot)
                return new(ReadinessStatus.Ready, "İki ayrı özel erişimli snapshot ve kararlılık doğrulandı.", snapshot);
            candidate.FirstSnapshot = snapshot;
            candidate.SnapshotAt = now;
            return new(ReadinessStatus.Waiting, "İlk içerik özeti alındı; ikinci doğrulama bekleniyor.");
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        {
            candidate.FirstSnapshot = null;
            candidate.StableSince = now;
            candidate.Observations = 0;
            return new(ReadinessStatus.Waiting, "Dosya henüz özel erişimle okunamıyor veya değişiyor. " + ex.Message);
        }
    }
}
