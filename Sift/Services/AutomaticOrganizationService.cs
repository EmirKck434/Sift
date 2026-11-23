using System.Text.Json;
using Sift.Data;
using Sift.Models;

namespace Sift.Services;

public sealed class AutomaticOrganizationService : IAsyncDisposable
{
    private readonly IRuleRepository rules;
    private readonly IFileHistoryRepository history;
    private readonly FileOperationCoordinator coordinator;
    private readonly FileMoveService moves;
    private readonly Func<string, IFolderWatchSource> createWatcher;
    private readonly TimeProvider clock;
    private readonly WatchOptions options;
    private readonly object sync = new();
    private readonly List<AutomaticEvent> events = [];
    private Session? active;
    private AutomaticState state;
    private string folder = "";
    private string message = "Otomatik düzenleme kapalı. Başlatılmadıkça dosya işlenmez.";
    private int pending, moved, skipped;
    private bool movingFile;
    private long revision;
    private bool disposed;

    private sealed class Session(string folder)
    {
        internal readonly Guid Id = Guid.NewGuid();
        internal readonly string Folder = folder;
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly TaskCompletionSource<bool> Initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Worker = Task.CompletedTask;
        internal bool Finished;
        internal string StopMessage = "İzleme durduruldu. Yeniden başlatmak kullanıcıya bırakıldı.";
    }

    public event Action<AutomaticProgress>? ProgressChanged;
    public event Action? FilesMoved;

    public AutomaticOrganizationService(IRuleRepository rules, IFileHistoryRepository history,
        FileOperationCoordinator? coordinator = null, IFileMoveStore? moveStore = null,
        Func<string, IFolderWatchSource>? createWatcher = null, WatchOptions? options = null, TimeProvider? clock = null)
    {
        this.rules = rules; this.history = history;
        this.coordinator = coordinator ?? FileOperationCoordinator.Shared;
        moves = new FileMoveService(moveStore, history, this.coordinator);
        this.createWatcher = createWatcher ?? (path => new FolderWatchService(path));
        this.options = options ?? new(); this.options.Validate();
        this.clock = clock ?? TimeProvider.System;
    }

    public AutomaticProgress GetProgress()
    {
        lock (sync) return new(revision, state, folder, movingFile, pending, moved, skipped, message, events.ToArray());
    }

    public Task<bool> StartAsync(string sourceFolder, bool isConfirmed)
    {
        if (!isConfirmed) return Task.FromResult(false);
        string normalized = PreviewPathService.NormalizeFolder(sourceFolder);
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (active is { Finished: false }) throw new InvalidOperationException("Önce mevcut izlemeyi durdurun.");
            var session = new Session(normalized);
            var stopRegistration = coordinator.RegisterAutomaticStop(() => RequestStop("Manuel taşıma veya Undo için otomatik izleme durduruldu."));
            active = session; folder = normalized; state = AutomaticState.Starting;
            pending = moved = skipped = 0; events.Clear();
            message = "Başlangıç envanteri hazırlanıyor; henüz hiçbir dosya taşınamaz.";
            session.Worker = Task.Run(() => RunAsync(session, stopRegistration));
            return session.Initialized.Task;
        }
    }

    public void RequestStop(string reason = "İzleme durduruldu. Yeniden Başlat gerekir.")
    {
        lock (sync)
        {
            if (active is null || active.Finished || active.Cancellation.IsCancellationRequested) return;
            active.StopMessage = reason;
            state = AutomaticState.Stopping;
            message = reason + " Devam eden doğrulamanın/işlemin sonucu bekleniyor.";
            active.Cancellation.Cancel();
        }
        Publish();
    }

    public async Task StopAsync(string reason = "İzleme durduruldu. Yeniden Başlat gerekir.")
    {
        RequestStop(reason);
        Task worker;
        lock (sync) worker = active?.Worker ?? Task.CompletedTask;
        await worker.ConfigureAwait(false);
    }

    private async Task RunAsync(Session session, IDisposable registration)
    {
        var token = session.Cancellation.Token;
        bool fault = false;
        try
        {
            Publish();
            using var watcher = createWatcher(session.Folder);
            WatchDirectoryIdentity root;
            List<OrganizationRule> approvedRules;
            string fingerprint;
            HashSet<string> baseline;
            HashSet<string> baselinePaths;
            using (coordinator.Enter(token))
            {
                token.ThrowIfCancellationRequested();
                using (var lease = history.Open()) new FileHistoryRecoveryService().Inspect(lease);
                approvedRules = rules.Load().Select(RuleValues.Normalize).ToList();
                if (!approvedRules.Any(r => r.IsActive)) throw new InvalidOperationException("Aktif kural yok; izleme başlatılmadı.");
                fingerprint = Fingerprint(approvedRules);
                root = watcher.ReadIdentity();
                watcher.Start(); // Önce olaylar, sonra tam başlangıç envanteri.
                var initial = watcher.ReadFiles(options.MaximumFiles, token);
                baseline = initial.Select(o => o.IdentityKey).ToHashSet(StringComparer.Ordinal);
                baselinePaths = initial.Select(o => o.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (watcher.ReadIdentity() != root) throw new IOException("Başlangıçta kaynak klasörün fiziksel kimliği değişti.");
                var initialSignals = watcher.TakeSignals();
                if (initialSignals.Overflow || initialSignals.FatalError is not null)
                    throw new IOException("Başlangıç olayları güvenilir değil; otomatik düzenleme başlamadı.", initialSignals.FatalError);
                // Başlangıç sınırında gelen/değişenler de eski envantere katılır; toplu taşıma yapılmaz.
                if (initialSignals.Changed)
                {
                    var boundary = watcher.ReadFiles(options.MaximumFiles, token);
                    baseline.UnionWith(boundary.Select(o => o.IdentityKey));
                    baselinePaths.UnionWith(boundary.Select(o => o.Path));
                }
                if (watcher.HasPendingError || watcher.ReadIdentity() != root)
                    throw new IOException("Başlangıç envanteri tamamlanmadan izleme güvenilirliğini kaybetti.");
                token.ThrowIfCancellationRequested();
            }
            lock (sync) { state = AutomaticState.Watching; message = $"İzleme açık. Başlangıçtaki {baseline.Count:N0} dosya işlenmeyecek."; }
            AddEvent("", "Başlatıldı", message);
            session.Initialized.TrySetResult(true);

            var readiness = new FileReadinessService(options, clock);
            var candidates = new Dictionary<string, FileReadinessService.Candidate>(StringComparer.OrdinalIgnoreCase);
            var terminal = new Dictionary<string, string>(StringComparer.Ordinal);
            var timedOut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var succeeded = new HashSet<string>(StringComparer.Ordinal);
            long lastScan = clock.GetTimestamp();
            bool firstScan = true;
            long? lastOverflow = null;

            bool Current()
            {
                if (token.IsCancellationRequested) return false;
                lock (sync) if (active != session || state != AutomaticState.Watching) return false;
                return watcher.ReadIdentity() == root && Fingerprint(rules.Load()) == fingerprint;
            }

            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (!Current())
                {
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("Kaynak klasör veya kurallar değişti. Yeniden başlatmak için Başlat kullanın.");
                }
                var signals = watcher.TakeSignals();
                var now = clock.GetTimestamp();
                if (signals.FatalError is not null) throw new IOException("Klasör izleyici güvenilir biçimde çalışamıyor.", signals.FatalError);
                if (signals.Overflow)
                {
                    if (lastOverflow is long previous && clock.GetElapsedTime(previous, now) < TimeSpan.FromMinutes(5))
                        throw new IOException("Tekrarlanan izleyici tampon taşması; otomatik düzenleme durduruldu.");
                    lastOverflow = now;
                    AddEvent("", "Yeniden tarama", "İzleyici tamponu taştı. Taşımadan önce tam doğrudan klasör envanteri yenileniyor.");
                }
                // Her çevrim güncel metadata okunur; 30 saniyelik tarama olay gelmese de zorunludur.
                // Olaylar aynı tarama talebinde birleştirilir; callback içinde dosya işi yapılmaz.
                bool rescanDue = firstScan || clock.GetElapsedTime(lastScan, now) >= options.RescanInterval;
                if (signals.Changed || signals.Overflow || rescanDue || candidates.Count > 0)
                {
                    if (rescanDue)
                    {
                        // Undo/manuel işlem, sağlık okumasının geçmiş kilidini de bekler.
                        using var healthOperation = coordinator.Enter(token);
                        token.ThrowIfCancellationRequested();
                        using var health = history.Open();
                    }
                    var observed = watcher.ReadFiles(options.MaximumFiles, token, requireComplete: false);
                    if (!Current())
                    {
                        token.ThrowIfCancellationRequested();
                        throw new InvalidOperationException("Tarama sırasında oturum kapsamı değişti.");
                    }
                    var present = observed.Select(o => o.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var gone in candidates.Keys.Where(key => !present.Contains(key)).ToArray())
                    {
                        AddEvent(Path.GetFileName(candidates[gone].Observation.Path), "Atlandı", "Dosya artık bu kaynak yolunda değil veya adı değişti; bu aday işlenmedi.");
                        candidates.Remove(gone); lock (sync) skipped++;
                    }
                    foreach (var observation in observed)
                    {
                        if (baseline.Contains(observation.IdentityKey) || baselinePaths.Contains(observation.Path) || succeeded.Contains(observation.IdentityKey))
                        { candidates.Remove(observation.Path); continue; }
                        if (terminal.TryGetValue(observation.Key, out var oldSignature) && oldSignature == observation.Signature)
                        { candidates.Remove(observation.Path); continue; }
                        if (timedOut.Contains(observation.Path)) { candidates.Remove(observation.Path); continue; }
                        if (!candidates.TryGetValue(observation.Path, out var candidate)
                            || (candidate.Observation.Identity.FileId != 0 && observation.Identity.FileId != 0
                                && candidate.Observation.IdentityKey != observation.IdentityKey))
                        {
                            candidate = readiness.CreateCandidate(observation);
                            candidates[observation.Path] = candidate;
                        }
                        var ready = readiness.Check(candidate, observation, token);
                        if (ready.Status == ReadinessStatus.Waiting)
                        {
                            if (candidate.LastMessage != ready.Detail)
                            { candidate.LastMessage = ready.Detail; AddEvent(Path.GetFileName(observation.Path), "Bekliyor", ready.Detail); }
                            continue;
                        }
                        if (ready.Status is ReadinessStatus.Rejected or ReadinessStatus.TimedOut)
                        {
                            terminal[observation.Key] = observation.Signature;
                            if (ready.Status == ReadinessStatus.TimedOut) timedOut.Add(observation.Path);
                            candidates.Remove(observation.Path); lock (sync) skipped++;
                            AddEvent(Path.GetFileName(observation.Path), "Atlandı", ready.Detail);
                            continue;
                        }
                        token.ThrowIfCancellationRequested();
                        var file = new FileItem
                        {
                            FullPath = observation.Path, Name = Path.GetFileName(observation.Path), Extension = Path.GetExtension(observation.Path),
                            SizeInBytes = observation.Length, LastModified = observation.LastWriteUtc.ToLocalTime()
                        };
                        var plan = new PreviewService().Build([file], session.Folder, approvedRules, token).Items.Single();
                        if (plan.Status != PreviewStatus.Planned)
                        {
                            terminal[observation.Key] = observation.Signature;
                            candidates.Remove(observation.Path); lock (sync) skipped++;
                            AddEvent(file.Name, "Atlandı", plan.StatusText + ". " + plan.Detail);
                            continue;
                        }
                        if (plan.SourceSnapshot != ready.Snapshot)
                        {
                            readiness.RestartChecks(candidate, observation);
                            AddEvent(file.Name, "Bekliyor", "Dosya hazırlık ve planlama arasında değişti; tekrar doğrulanacak.");
                            continue;
                        }
                        var authorization = new AutomaticMoveAuthorization(session.Id, session.Folder, plan,
                            () => !watcher.HasPendingError && Current(), token);
                        FileMoveResult result;
                        lock (sync) movingFile = true;
                        Publish();
                        try { result = moves.Execute(new(session.Folder, [plan], true, true, MoveOrigin.Automatic, authorization), token); }
                        finally { lock (sync) movingFile = false; Publish(); }
                        if (result.MovedCount == 0 && result.WasCancelled && !token.IsCancellationRequested && watcher.HasPendingError)
                        {
                            readiness.RestartChecks(candidate, observation);
                            AddEvent(file.Name, "Bekliyor", "İzleyici hatası nedeniyle taşıma reddedildi; yeniden tarama bekleniyor.");
                            break;
                        }
                        candidates.Remove(observation.Path);
                        terminal[observation.Key] = observation.Signature;
                        if (result.MovedCount > 0)
                        {
                            succeeded.Add(observation.IdentityKey); lock (sync) moved += result.MovedCount;
                            FilesMoved?.Invoke();
                        }
                        else { lock (sync) skipped++; }
                        foreach (var outcome in result.Items) AddEvent(file.Name, outcome.StatusText, outcome.Detail);
                        if (result.StopReason != FileMoveStopReason.None)
                            throw new IOException("Geçmiş veya tamamlanma doğrulaması güvenilir değil; otomatik düzenleme durduruldu: " + result.StopReason);
                        token.ThrowIfCancellationRequested();
                        if (!Current())
                        {
                            token.ThrowIfCancellationRequested();
                            throw new InvalidOperationException("Taşıma sırasında kurallar/kaynak değişti; kalan işler durduruldu.");
                        }
                        // Bir çevrimde tek gerçek taşıma: stop ve izleyici hataları tekrar kontrol edilir.
                        break;
                    }
                    if (baseline.Count + terminal.Count + succeeded.Count > options.MaximumFiles * 3)
                        throw new IOException("Oturum envanteri sınırı doldu. Kontrolsüz bellek büyümesi yerine izleme durduruldu.");
                    if (rescanDue) { lastScan = now; firstScan = false; }
                }
                lock (sync) pending = candidates.Count;
                Publish();
                await Task.Delay(options.PollInterval, clock, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex) || ex is InvalidOperationException)
        {
            fault = true;
            AddEvent("", "Durduruldu", ex.Message);
            lock (sync) message = ex.Message + " Dosyalara otomatik işlem yapılmayacak; yeniden Başlat gerekir.";
        }
        finally
        {
            registration.Dispose();
            session.Initialized.TrySetResult(false);
            lock (sync)
            {
                session.Finished = true;
                pending = 0; movingFile = false;
                state = fault ? AutomaticState.Faulted : AutomaticState.Stopped;
                if (!fault) message = session.StopMessage;
            }
            session.Cancellation.Dispose();
            Publish();
        }
    }

    private static string Fingerprint(IEnumerable<OrganizationRule> source)
        => JsonSerializer.Serialize(source.Select(RuleValues.Normalize).ToArray());

    private void AddEvent(string name, string status, string detail)
    {
        lock (sync)
        {
            events.Insert(0, new(clock.GetLocalNow().DateTime, name, status, detail));
            if (events.Count > 200) events.RemoveRange(200, events.Count - 200);
        }
        Publish();
    }

    private void Publish()
    {
        AutomaticProgress progress;
        lock (sync)
        {
            revision++;
            progress = new(revision, state, folder, movingFile, pending, moved, skipped, message, events.ToArray());
        }
        ProgressChanged?.Invoke(progress);
    }

    public async ValueTask DisposeAsync()
    {
        lock (sync) disposed = true;
        await StopAsync("Uygulama kapatılıyor; izleme durduruldu.").ConfigureAwait(false);
    }
}
