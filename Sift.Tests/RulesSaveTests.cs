using System.Collections.Concurrent;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// In-memory repository/context fixtures only. No files, native moves or real dialogs.
internal static class RulesSaveTests
{
    public static void Run(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            var context = new TestContext();
            SynchronizationContext.SetSynchronizationContext(context);
            using var repository = new SaveRepository();
            var operation = new RulesLoadOperation(repository, TimeSpan.FromMilliseconds(150));
            var draft = new OrganizationRule { Name = "Draft", Keywords = ["lecture"], Extensions = ["pdf"] };
            List<OrganizationRule>? displayed = null;
            bool dirty = true;
            Exception? failure = null;
            int notifications = 0;
            var owner = Environment.CurrentManagedThreadId;
            Task Save(RulesLoadOperation op, Action<List<OrganizationRule>>? apply = null, Action? finished = null)
                => op.StartSaveAsync([draft], () => { }, apply ?? (saved =>
                {
                    check(Environment.CurrentManagedThreadId == owner, "Save UI result runs on its owner thread");
                    displayed = saved; dirty = false;
                }), ex => failure = ex, finished ?? (() => notifications++));
            var saving = Save(operation);
            check(repository.Entered.Wait(5000), "Slow Save worker entered the repository");
            check(operation.IsSaveOperation && operation.IsWorkerRunning && operation.IsLoading && !operation.AcceptsCommands,
                "Save is a single active repository operation with closed mutation admission");
            check(repository.SaveThread != owner, "Repository Save runs outside the UI thread");
            draft.Name = "Changed after admission"; draft.Keywords.Add("later"); draft.Extensions.Clear();
            int reads = repository.Reads;
            var second = Save(operation);
            var reload = operation.StartAsync(() => true, () => { }, _ => { }, _ => { }, () => { });
            check(ReferenceEquals(saving, second) && ReferenceEquals(saving, reload) && repository.Saves == 1 && repository.Reads == reads,
                "Second Save and Reload join the drain without performing more repository I/O");
            bool pulse = false; context.Post(_ => pulse = true, null); context.Pump(() => pulse);
            check(!saving.IsCompleted, "Owner message handling continues while Save is blocked");
            operation.SuspendForExit();
            check(!operation.WaitForIdleAsync().IsCompleted, "Exit asynchronously waits for real Save completion");
            repository.Release.Set(); context.Pump(() => saving.IsCompleted);
            check(operation.State == RulesLoadState.Completed && operation.SaveWorkerSucceeded && !dirty && notifications == 1,
                "Successful Save is acknowledged before dirty state clears and Exit drains");
            var persisted = repository.Saved ?? throw new InvalidOperationException("No saved snapshot");
            check(persisted.Single().Name == "Draft" && persisted.Single().Keywords.SequenceEqual(["lecture"])
                && persisted.Single().Extensions.SequenceEqual([".pdf"]), "UI mutations cannot alter the worker snapshot");
            check(displayed is not null && !ReferenceEquals(displayed[0], persisted[0])
                && !ReferenceEquals(displayed[0].Keywords, persisted[0].Keywords), "UI result and repository records have independent mutable lists");
            operation.ResumeAfterCancelledExit();
            check(operation.AcceptsCommands, "Successful save reopens commands after Exit is cancelled");

            repository.Prepare(fail: true); dirty = true;
            saving = Save(operation); check(repository.Entered.Wait(5000), "Failing Save worker entered");
            repository.Release.Set(); context.Pump(() => saving.IsCompleted);
            check(operation.State == RulesLoadState.RepositoryFailed && failure is IOException && dirty
                && operation.RequiresReload && !operation.AcceptsCommands, "Storage failure preserves dirty data and blocks further writes");
            operation.SuspendForExit();
            var consent = new ExitConfirmationGuard();
            check(!consent.Confirm(dirty, () => false) && operation.WaitForIdleAsync().IsCompleted,
                "Failed Save plus unsaved No leaves Exit cancelled after a nonfaulted drain");
            operation.ResumeAfterCancelledExit();
            check(!operation.AcceptsCommands, "No cannot unlock a failed save session");
            var recovery = operation.StartAsync(() => true, () => { }, _ => { }, _ => { }, () => { });
            context.Pump(() => recovery.IsCompleted);
            check(operation.State == RulesLoadState.Completed && operation.AcceptsCommands, "Explicit applied Reload recovers the save session");

            repository.Prepare(); context.ThrowOnPost = true; dirty = true;
            saving = Save(operation); check(repository.Entered.Wait(5000), "Dispatch-failure Save worker entered");
            repository.Release.Set(); Until(() => saving.IsCompleted);
            check(operation.SaveWorkerSucceeded && operation.State == RulesLoadState.UiUpdateFailed && dirty && !operation.IsLoading,
                "Committed Save with throwing Post is not misreported as disk failure or permanent busy");
            check(operation.RequiresReload && !operation.AcceptsCommands && operation.WaitForIdleAsync().IsCompletedSuccessfully,
                "Save dispatch failure blocks stale writes without trapping Exit on a faulted Task");
            int savedCount = repository.Saves;
            Save(operation);
            check(repository.Saves == savedCount, "Dispatch failure never triggers automatic Save retry");
            operation.SuspendForExit();
            check(consent.Confirm(dirty, () => true), "Unsaved Yes still permits shutdown after failed Save delivery");
            operation.RequestShutdown(); context.ThrowOnPost = false; context.Drain();
            check(dirty && operation.IsShuttingDown, "Late queued Save callback cannot clear dirty state after shutdown");

            var lost = new RulesLoadOperation(repository, TimeSpan.FromMilliseconds(150));
            repository.Prepare(); saving = Save(lost); check(repository.Entered.Wait(5000), "Lost-callback Save worker entered");
            repository.Release.Set(); Until(() => lost.WaitForWorkerAsync().IsCompleted);
            check(!saving.IsCompleted && lost.SaveWorkerSucceeded, "Disk Save completion is separate from UI acknowledgement");
            Until(() => saving.IsCompleted);
            check(lost.State == RulesLoadState.UiUpdateFailed && lost.RequiresReload && lost.LastError is TimeoutException,
                "Lost callback deadline means UI uncertainty, never disk cancellation or automatic retry");
            context.Drain(); check(dirty, "Late Save callback after the deadline cannot apply its stale result");

            var applyFailure = new RulesLoadOperation(repository);
            repository.Prepare(); saving = Save(applyFailure, _ => throw new InvalidOperationException("Binding failure"));
            check(repository.Entered.Wait(5000), "UI-failure Save worker entered");
            repository.Release.Set(); context.Pump(() => saving.IsCompleted);
            check(applyFailure.SaveWorkerSucceeded && applyFailure.RequiresReload && applyFailure.State == RulesLoadState.UiUpdateFailed,
                "Committed Save plus UI application failure is terminal and write-blocked");

            var shutdown = new RulesLoadOperation(repository);
            repository.Prepare(); saving = Save(shutdown); check(repository.Entered.Wait(5000), "Shutdown Save worker entered");
            shutdown.RequestShutdown();
            check(!saving.IsCompleted && shutdown.IsWorkerRunning, "Shutdown cannot abandon an in-progress repository Save");
            repository.Release.Set(); Until(() => saving.IsCompleted);
            check(shutdown.State == RulesLoadState.NotApplied && shutdown.SaveWorkerSucceeded && dirty,
                "Shutdown records worker completion while suppressing late Save presentation");

            var admitted = new RulesLoadOperation(repository); admitted.SuspendForExit(); repository.Prepare();
            var refused = Save(admitted);
            check(refused.IsCompleted && !repository.Entered.IsSet, "Exit rejects a newly requested Save");
            saving = admitted.StartSaveAsync([draft], () => { }, _ => { }, _ => { }, () => { }, finishAdmittedCommand: true);
            check(repository.Entered.Wait(5000), "An editor admitted before Exit can finish its Save");
            repository.Release.Set(); context.Pump(() => saving.IsCompleted);
            check(!admitted.AcceptsCommands && admitted.WaitForIdleAsync().IsCompleted, "Pre-Exit editor Save does not reopen Rules admission");

            var store = new MemoryStore();
            var json = new JsonRuleRepository(Path.Combine(Path.GetTempPath(), "Sift-Save-" + Guid.NewGuid().ToString("N"), "rules.json"), store);
            var protectedSave = new RulesLoadOperation(json);
            recovery = protectedSave.StartAsync(() => true, () => { }, _ => { }, _ => { }, () => { });
            context.Pump(() => recovery.IsCompleted);
            var valid = new OrganizationRule { Name = "User rule", TargetFolder = Path.GetTempPath(), Extensions = ["pdf"] };
            saving = protectedSave.StartSaveAsync([valid], () => { }, _ => { }, _ => { }, () => { });
            context.Pump(() => saving.IsCompleted);
            check(protectedSave.SaveWorkerSucceeded && store.Json!.Contains("User rule"), "Production JSON serialization and atomic-store sequence work on the Save worker");
            store.Json += "\n"; string externalJson = store.Json!;
            Exception? conflict = null;
            saving = protectedSave.StartSaveAsync([valid], () => { }, _ => { }, ex => conflict = ex, () => { });
            context.Pump(() => saving.IsCompleted);
            check(conflict is IOException && protectedSave.RequiresReload && store.Json == externalJson,
                "Async Save retains the production repository's external-change protection and preserves external JSON");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void Until(Func<bool> done)
    {
        long start = Environment.TickCount64;
        while (!done())
        {
            if (Environment.TickCount64 - start > 5000) throw new TimeoutException("Save fixture timed out");
            Thread.Sleep(1);
        }
    }
    private sealed class TestContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> queue = new();
        public bool ThrowOnPost;
        public override void Post(SendOrPostCallback callback, object? state)
        {
            queue.Enqueue((callback, state));
            if (ThrowOnPost) throw new InvalidOperationException("Simulated Post failure");
        }
        public void Drain() { while (queue.TryDequeue(out var item)) item.Callback(item.State); }
        public void Pump(Func<bool> done) => Until(() => { Drain(); return done(); });
    }
    private sealed class SaveRepository : IRuleRepository, IDisposable
    {
        public readonly ManualResetEventSlim Entered = new(false), Release = new(false);
        public int Saves, Reads, SaveThread;
        public bool Fail;
        public List<OrganizationRule>? Saved;
        public void Prepare(bool fail = false) { Entered.Reset(); Release.Reset(); Fail = fail; }
        public List<OrganizationRule> Load() { Reads++; return Saved?.Select(RuleValues.Normalize).ToList() ?? []; }
        public void Save(IReadOnlyCollection<OrganizationRule> rules)
        {
            Interlocked.Increment(ref Saves); SaveThread = Environment.CurrentManagedThreadId; Entered.Set();
            if (!Release.Wait(5000)) throw new TimeoutException("Save not released");
            if (Fail) throw new IOException("Simulated external change or storage failure");
            Saved = rules.ToList();
        }
        public void Dispose() { Release.Set(); Entered.Dispose(); Release.Dispose(); }
    }
    private sealed class MemoryStore : IJsonFileStore
    {
        public string? Json, Temporary;
        public string ReadAllText(string path) => Json ?? throw new FileNotFoundException();
        public void CreateDirectory(string path) { }
        public void WriteNewText(string path, string contents) => Temporary = contents;
        public void ReplaceFile(string source, string destination) { Json = Temporary; Temporary = null; }
        public void DeleteIfExists(string path) => Temporary = null;
    }
}
