using System.Text.Json;
using System.Text.Json.Nodes;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static void TestAutomaticOrganization(string root)
    {
        TestReadinessPolicy(root);
        TestAutomaticHistoryCompatibility(root);
        TestAutomaticSessions(root).GetAwaiter().GetResult();
        TestAutomaticHealthUndoCoordination(root).GetAwaiter().GetResult();
    }

    private static async Task TestAutomaticHealthUndoCoordination(string root)
    {
        string source = files.CreateDirectory(Path.Combine(root, "health-undo-source")).FullName;
        string target = files.CreateDirectory(Path.Combine(root, "health-undo-target")).FullName;
        string ruleFolder = files.CreateDirectory(Path.Combine(root, "health-undo-rules")).FullName;
        var rules = files.RuleRepository(Path.Combine(ruleFolder, "rules.json"));
        rules.Save([Rule(target)]);
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var history = new BlockingAutomaticHealthHistory(files.HistoryRepository(files.HistoryPath("health-undo.json")), reached, release);
        var coordinator = new FileOperationCoordinator();
        await using var automatic = new AutomaticOrganizationService(rules, history, coordinator, files.CreateMoveStore());
        Check(await automatic.StartAsync(source, true), "Health/Undo fixture starts");
        await WaitAutomatic(() => reached.IsSet, "Periodic health read holds the real history lease");
        var undo = Task.Run(() => new FileUndoService(history, files.CreateMoveStore(), coordinator).Execute([], true));
        try
        {
            await WaitAutomatic(() => automatic.GetProgress().State == AutomaticState.Stopping, "Undo requests monitoring stop");
            Check(!undo.IsCompleted, "Undo waits for automatic history health lease before opening the journal");
        }
        finally { release.Set(); }
        await undo.WaitAsync(TimeSpan.FromSeconds(10));
        await automatic.StopAsync();
        Check(automatic.GetProgress().State == AutomaticState.Stopped, "Cancellation during health read is a normal stop, not a scope fault");
    }

    private sealed class BlockingAutomaticHealthHistory(Sift.Data.IFileHistoryRepository inner,
        ManualResetEventSlim reached, ManualResetEventSlim release) : Sift.Data.IFileHistoryRepository
    {
        private int opens;
        public Sift.Data.IFileHistorySession Open()
        {
            var session = inner.Open();
            try
            {
                // First open is startup recovery, second is the first periodic health check.
                if (Interlocked.Increment(ref opens) == 2)
                {
                    reached.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("Health/Undo barrier timed out.");
                }
                return session;
            }
            catch { session.Dispose(); throw; }
        }
    }

    private static void TestReadinessPolicy(string root)
    {
        // Saf politika testi: fiziksel dosya yerine açıkça enjekte edilen snapshot.
        // Native/handle davranışını doğruladığı iddia edilmez.
        var clock = new ReadinessClock();
        DateTime created = clock.GetUtcNow().UtcDateTime;
        var identity = new FileIdentity(@"\\?\Volume{00000000-0000-0000-0000-000000000001}\fixture\new.pdf", 1, 1, 1);
        var observation = new FileObservation(Path.Combine(root, "new.pdf"), identity, 10, created, created, FileAttributes.Archive);
        Check(observation.IdentityKey == (observation with { CreatedUtc = created.AddDays(1), Path = Path.Combine(root, "renamed.pdf") }).IdentityKey,
            "Inventory identity survives rename/creation-time edits; old files remain excluded");
        var snapshot = new FileSnapshot(10, created, created, new string('A', 64), FileAttributes.Archive, identity);
        int captures = 0;
        var ready = new FileReadinessService(clock: clock, capture: (_, token) => { token.ThrowIfCancellationRequested(); captures++; return snapshot; });
        var candidate = ready.CreateCandidate(observation);
        Check(ready.Check(candidate, observation, default).Status == ReadinessStatus.Waiting, "New file is not immediately ready");
        clock.Advance(TimeSpan.FromSeconds(3));
        ready.Check(candidate, observation, default);
        clock.Advance(TimeSpan.FromSeconds(2));
        Check(ready.Check(candidate, observation, default).Status == ReadinessStatus.Waiting && captures == 1, "Quiet metadata still requires two independent snapshots");
        clock.Advance(TimeSpan.FromSeconds(2));
        Check(ready.Check(candidate, observation, default).Status == ReadinessStatus.Ready && captures == 2, "Two matching exclusive-read snapshots required");
        var changing = observation with { Length = 11, LastWriteUtc = created.AddSeconds(1) };
        snapshot = snapshot with { Length = 11, LastWriteTimeUtc = changing.LastWriteUtc };
        Check(ready.Check(candidate, changing, default).Status == ReadinessStatus.Waiting, "Size/time change resets the stability window and previous hash");
        foreach (string extension in new[] { ".crdownload", ".part", ".tmp", ".PARTIAL", ".download" })
        {
            var temporary = observation with { Path = Path.ChangeExtension(observation.Path, extension) };
            candidate = ready.CreateCandidate(temporary);
            int before = captures;
            clock.Advance(TimeSpan.FromSeconds(10));
            Check(ready.Check(candidate, temporary, default).Status == ReadinessStatus.Waiting && captures == before, "Temporary download extension never hashed/moved: " + extension);
        }
        candidate = ready.CreateCandidate(observation);
        clock.Advance(TimeSpan.FromMinutes(5));
        Check(ready.Check(candidate, observation, default).Status == ReadinessStatus.TimedOut, "Unready candidate expires with an explicit status");
        candidate = ready.CreateCandidate(observation);
        Check(ready.Check(candidate, observation with { Attributes = FileAttributes.ReparsePoint }, default).Status == ReadinessStatus.Rejected, "Readiness rejects reparse point");
        Check(ready.Check(candidate, observation with { Identity = identity with { LinkCount = 2 } }, default).Status == ReadinessStatus.Rejected, "Readiness rejects hard link");
        Check(ready.Check(candidate, observation with { Identity = new("", 0, 0, 0), ObservationError = "busy" }, default).Status == ReadinessStatus.Waiting, "Unknown metadata is waiting, never a ready file");
        using var stopped = new CancellationTokenSource(); stopped.Cancel();
        Throws<OperationCanceledException>(() => ready.Check(candidate, observation, stopped.Token), "Readiness honours cancellation before I/O");

        var inaccessible = new FileReadinessService(clock: clock, capture: (_, _) => throw new IOException("Writer still holds file"));
        candidate = inaccessible.CreateCandidate(observation);
        inaccessible.Check(candidate, observation, default); clock.Advance(TimeSpan.FromSeconds(3));
        inaccessible.Check(candidate, observation, default); clock.Advance(TimeSpan.FromSeconds(3));
        Check(inaccessible.Check(candidate, observation, default).Status == ReadinessStatus.Waiting, "Sharing failure never becomes ready");
    }

    private static void TestAutomaticHistoryCompatibility(string root)
    {
        var fixture = MoveFixture(root, "legacy-origin.pdf");
        string historyPath = files.HistoryPath("legacy-origin.json");
        var history = files.HistoryRepository(historyPath);
        var moved = CreateMoveService(history: history).Execute(Approved(fixture.SourceFolder, fixture.Item));
        Check(moved.MovedCount == 1, "Legacy-origin fixture moved");
        var json = JsonNode.Parse(files.ReadAllText(historyPath))!.AsArray();
        foreach (var node in json) { node!.AsObject().Remove("Origin"); node.AsObject().Remove("AutomaticSessionId"); }
        files.WriteAllText(historyPath, json.ToJsonString());
        using (var session = history.Open())
        {
            var entry = session.Entries.Single();
            Check(entry.Origin == MoveOrigin.Manual && entry.AutomaticSessionId is null, "Old history defaults to Manual without losing records");
            Throws<JsonException>(() => session.Save(entry with { Origin = MoveOrigin.Automatic }), "Automatic history requires a real session ID");
        }
        var probe = new MoveStoreProbe(files.CreateMoveStore());
        var result = CreateMoveService(probe, history).Execute(Approved(fixture.SourceFolder, fixture.Item) with { Origin = MoveOrigin.Automatic });
        Check(result.SkippedCount == 1 && probe.Calls == 0, "Origin=Automatic and IsConfirmed=true alone cannot authorize a move");
    }

    private static async Task TestAutomaticSessions(string root)
    {
        var fastRescan = new WatchOptions { RescanInterval = TimeSpan.FromSeconds(1) }; // Readiness limits are unchanged.
        var caseRoot = files.CreateDirectory(Path.Combine(root, "automatic-session")).FullName;
        var rulesFolder = files.CreateDirectory(Path.Combine(root, "automatic-rule-store")).FullName;
        var source = files.CreateDirectory(Path.Combine(caseRoot, "source")).FullName;
        var target = files.CreateDirectory(Path.Combine(caseRoot, "target")).FullName;
        string old = Path.Combine(source, "old.pdf"), fresh = Path.Combine(source, "fresh.pdf");
        files.WriteAllText(old, "existing file must remain");
        var ruleStore = files.RuleRepository(Path.Combine(rulesFolder, "session.json"));
        ruleStore.Save([Rule(target)]);
        var history = files.HistoryRepository(files.HistoryPath("automatic-session.json"));
        var coordination = new FileOperationCoordinator();
        ScriptedWatchSource? scripted = null;
        await using (var engine = new AutomaticOrganizationService(ruleStore, history, coordination, files.CreateMoveStore(),
            path => scripted = new ScriptedWatchSource(new FolderWatchService(path)) { SuppressChanged = true }, fastRescan))
        {
            Check(engine.GetProgress().State == AutomaticState.Stopped, "Automatic mode defaults to stopped");
            Check(!await engine.StartAsync(source, false) && scripted is null, "No Start confirmation means no watcher/I/O");
            Check(await engine.StartAsync(source, true), "Initial inventory completes before Watching");
            Check(engine.GetProgress().State == AutomaticState.Watching && files.FileExists(old), "Old inventory is not moved");
            string nested = files.CreateDirectory(Path.Combine(source, "nested")).FullName;
            files.WriteAllText(Path.Combine(nested, "nested.pdf"), "must not be scanned recursively");
            files.WriteAllText(fresh, "new file, created after explicit Start");
            await WaitAutomatic(() => engine.GetProgress().Moved == 1, "Periodic rescan must find a missed Created event");
            Check(files.FileExists(old) && !files.FileExists(fresh) && files.ReadAllText(Path.Combine(target, "fresh.pdf")) == "new file, created after explicit Start", "Only new direct file moved; contents preserved");
            Check(files.FileExists(Path.Combine(nested, "nested.pdf")) && !files.FileExists(Path.Combine(target, "nested.pdf")), "Subfolder files are never watched/scanned");
            Sift.Models.FileHistoryEntry entry;
            using (var session = history.Open()) entry = session.Entries.Single();
            Check(entry.Origin == MoveOrigin.Automatic && entry.AutomaticSessionId is not null, "Automatic move has persistent provenance and Undo snapshots");
            for (int i = 0; i < 20; i++) scripted!.Changed();
            await Task.Delay(1200);
            Check(engine.GetProgress().Moved == 1, "Duplicate events cannot repeat a completed move");
            string temporary = Path.Combine(source, "download.crdownload");
            files.WriteAllText(temporary, "fake incomplete download");
            await WaitAutomatic(() => engine.GetProgress().Pending > 0, "Temporary download should wait");
            await Task.Delay(6000);
            Check(files.FileExists(temporary) && engine.GetProgress().Moved == 1, "Temporary download is never automatically moved");
            string finalName = Path.Combine(source, "download.pdf");
            files.RenameFile(temporary, finalName);
            await WaitAutomatic(() => engine.GetProgress().Moved == 2, "Renamed completed download is re-evaluated");
            Check(files.ReadAllText(Path.Combine(target, "download.pdf")) == "fake incomplete download", "Producer rename preserves file contents");
            using (var session = history.Open()) entry = session.Entries.Single(e => e.FileName == "fresh.pdf");
            var undo = new FileUndoService(history, files.CreateMoveStore(), coordination).Execute([entry.Id], true);
            await engine.StopAsync();
            Check(undo.UndoneCount == 1 && files.FileExists(fresh) && engine.GetProgress().State == AutomaticState.Stopped, "Undo stops monitoring before restoring the file");
            Check(await engine.StartAsync(source, true), "Explicit restart builds a new baseline");
            files.WriteAllText(old, "atomically replaced old file");
            await Task.Delay(2200);
            Check(engine.GetProgress().Moved == 0 && files.FileExists(fresh) && files.FileExists(old), "Restored and replaced baseline paths are not automatically moved");
            string queued = Path.Combine(source, "queued.pdf"); files.WriteAllText(queued, "will be stopped before readiness");
            using (var writer = files.OpenExclusiveRead(queued))
            {
                await WaitAutomatic(() => engine.GetProgress().Pending > 0, "New file should enter readiness queue");
                await Task.Delay(6000);
                Check(engine.GetProgress().Moved == 0 && !files.FileExists(Path.Combine(target, "queued.pdf")), "Locked file cannot become ready/move");
            }
            await engine.StopAsync();
            Check(files.FileExists(queued) && !files.FileExists(Path.Combine(target, "queued.pdf")), "Stop discards pending work; no later move");
        }

        // Each independent fault fixture uses its own owned folders/history.
        foreach (string failure in new[] { "inventory", "rules", "history", "overflow", "fatal", "source" })
        {
            var folder = files.CreateDirectory(Path.Combine(root, "automatic-fault-" + failure)).FullName;
            var output = files.CreateDirectory(Path.Combine(root, "automatic-output-" + failure)).FullName;
            string pdf = Path.Combine(folder, "pending.pdf");
            var repository = files.RuleRepository(Path.Combine(rulesFolder, "fault-" + failure + ".json")); repository.Save([Rule(output)]);
            string journalPath = files.HistoryPath("auto-history-" + failure + ".json");
            var journal = files.HistoryRepository(journalPath);
            ScriptedWatchSource? watcher = null;
            await using var service = new AutomaticOrganizationService(repository, journal, new(), files.CreateMoveStore(),
                path => watcher = new(new FolderWatchService(path)) { FailInventory = failure == "inventory" }, fastRescan);
            bool started = await service.StartAsync(folder, true);
            if (failure == "inventory")
            {
                Check(!started && service.GetProgress().Moved == 0 && service.GetProgress().State == AutomaticState.Faulted, "Incomplete initial inventory fails closed");
                continue;
            }
            Check(started, "Fault fixture starts safely: " + failure);
            files.WriteAllText(pdf, "unready pending file");
            if (failure == "rules")
            {
                var updated = Rule(output); updated.Name = "changed"; repository.Save([updated]);
            }
            else if (failure == "history") files.WriteAllText(journalPath, "{broken");
            else if (failure == "fatal") watcher!.Fatal();
            else if (failure == "source") watcher!.ChangeIdentity = true;
            else if (failure == "overflow")
            {
                watcher!.Overflow();
                await WaitAutomatic(() => service.GetProgress().Events.Any(e => e.Status == "Yeniden tarama"), "Overflow triggers a reconciliation scan");
                watcher.Overflow();
            }
            await WaitAutomatic(() => service.GetProgress().State == AutomaticState.Faulted, "Unsafe session must stop: " + failure);
            Check(files.FileExists(pdf) && !files.FileExists(Path.Combine(output, "pending.pdf")), "Fault never moves pending source: " + failure);
            if (failure == "history") Check(files.ReadAllText(journalPath) == "{broken", "Corrupt journal preserved without reset");
        }
    }

    private static async Task WaitAutomatic(Func<bool> condition, string message)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException(message);
            await Task.Delay(50);
        }
        Check(true, message);
    }

    private sealed class ReadinessClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(ticks);
        public void Advance(TimeSpan duration) => ticks += duration.Ticks;
    }

    private sealed class ScriptedWatchSource(IFolderWatchSource inner) : IFolderWatchSource
    {
        public bool SuppressChanged { get; init; }
        public bool FailInventory { get; init; }
        public volatile bool ChangeIdentity;
        private int changed, overflow, fatal;
        public bool HasPendingError => Volatile.Read(ref overflow) != 0 || Volatile.Read(ref fatal) != 0 || inner.HasPendingError;
        public void Changed() => Interlocked.Exchange(ref changed, 1);
        public void Overflow() => Interlocked.Exchange(ref overflow, 1);
        public void Fatal() => Interlocked.Exchange(ref fatal, 1);
        public void Start() => inner.Start();
        public WatchDirectoryIdentity ReadIdentity()
        {
            var identity = inner.ReadIdentity();
            return ChangeIdentity ? identity with { FileId = identity.FileId + 1 } : identity;
        }
        public IReadOnlyList<FileObservation> ReadFiles(int maximumFiles, CancellationToken token, bool requireComplete = true)
        {
            if (FailInventory && requireComplete) throw new IOException("Simulated incomplete inventory");
            return inner.ReadFiles(maximumFiles, token, requireComplete);
        }
        public WatchSignals TakeSignals()
        {
            var actual = inner.TakeSignals();
            return new((!SuppressChanged && actual.Changed) || Interlocked.Exchange(ref changed, 0) != 0,
                actual.Overflow || Interlocked.Exchange(ref overflow, 0) != 0,
                Interlocked.Exchange(ref fatal, 0) != 0 ? new IOException("Simulated watcher failure") : actual.FatalError);
        }
        public void Dispose() => inner.Dispose();
    }
}
