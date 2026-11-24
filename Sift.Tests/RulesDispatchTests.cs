using System.Collections.Concurrent;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// Pure fault injection: no forms, file operations or real repository paths.
internal static class RulesDispatchTests
{
    public static void Run(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            var context = new FaultContext { ThrowOnPost = true };
            SynchronizationContext.SetSynchronizationContext(context);
            var repository = new MemoryRepository();
            var operation = new RulesLoadOperation(repository, TimeSpan.FromSeconds(2));
            int applied = 0, failed = 0;
            List<OrganizationRule> view = [new() { Name = "Unsaved draft" }];
            bool unsaved = true;
            Task Start(RulesLoadOperation op, Func<bool>? confirm = null, Action<List<OrganizationRule>>? apply = null)
                => op.StartAsync(confirm ?? (() => true), () => { }, apply ?? (rules => { view = rules; applied++; unsaved = false; }),
                    _ => failed++, () => { });
            var task = Start(operation);
            Until(() => task.IsCompleted);
            check(operation.State == RulesLoadState.UiUpdateFailed && !operation.IsLoading && !operation.IsWorkerRunning,
                "Throwing Post produces a terminal UI failure, not permanent busy");
            check(task.IsCompletedSuccessfully && operation.WaitForWorkerAsync().IsCompleted,
                "Worker and Exit drain complete without reporting load success");
            check(repository.Version == 1 && applied == 0 && failed == 0 && unsaved && view.Single().Name == "Unsaved draft",
                "Repository advanced but the undispatched result does not erase the draft or invoke UI callbacks");
            check(operation.RequiresReload && !operation.AcceptsCommands && operation.CanLoad,
                "An inconsistent session blocks mutations but permits an explicit recovery Reload");
            operation.SuspendForExit();
            check(operation.WaitForIdleAsync().IsCompleted, "Terminal dispatch failure does not trap Exit on a faulted task");
            var guard = new ExitConfirmationGuard();
            check(!guard.Confirm(unsaved, () => false), "Unsaved No still rejects Exit after dispatch failure");
            operation.ResumeAfterCancelledExit();
            check(unsaved && !operation.AcceptsCommands && operation.RequiresReload,
                "No restores the open session without granting stale-write access");

            int reads = repository.Version;
            task = Start(operation, () => false);
            check(task.IsCompleted && repository.Version == reads && operation.RequiresReload && unsaved,
                "Cancelling recovery Reload retains the draft and the safety barrier");
            var healthy = new FaultContext();
            SynchronizationContext.SetSynchronizationContext(healthy);
            task = Start(operation);
            healthy.PumpUntil(() => task.IsCompleted);
            check(operation.State == RulesLoadState.Completed && operation.AcceptsCommands && !operation.RequiresReload
                && applied == 1 && view.Single().Name == "Version 2" && !unsaved,
                "Only a fully applied recovery Reload reconciles the repository and unlocks commands");
            context.Drain();
            check(view.Single().Name == "Version 2" && applied == 1, "A queued callback from a throwing Post cannot overwrite recovery");

            var lost = new FaultContext();
            SynchronizationContext.SetSynchronizationContext(lost);
            var drop = new RulesLoadOperation(repository, TimeSpan.FromMilliseconds(250));
            task = Start(drop);
            Until(() => drop.State == RulesLoadState.AwaitingUi || task.IsCompleted);
            check(drop.WaitForWorkerAsync().IsCompleted && !task.IsCompleted && drop.IsLoading,
                "Finished disk work is distinct from a pending UI application");
            Until(() => task.IsCompleted); // Deliberately do not deliver the queued callback.
            check(drop.State == RulesLoadState.UiUpdateFailed && drop.LastError is TimeoutException && drop.RequiresReload,
                "An unacknowledged Post times out conservatively instead of waiting forever");
            int before = applied;
            lost.Drain();
            check(applied == before && !drop.AcceptsCommands, "Late delivery after the UI deadline remains fenced off");
            drop.SuspendForExit();
            check(guard.Confirm(true, () => true) && drop.WaitForIdleAsync().IsCompleted,
                "Unsaved Yes can proceed to shutdown after the worker has finished");
            drop.RequestShutdown();
            check(drop.IsShuttingDown && !drop.AcceptsCommands, "Approved shutdown cannot reopen the failed Rules session");

            SynchronizationContext.SetSynchronizationContext(healthy);
            var readFailure = new RulesLoadOperation(new MemoryRepository { Fail = true });
            task = Start(readFailure);
            healthy.PumpUntil(() => task.IsCompleted);
            check(readFailure.State == RulesLoadState.RepositoryFailed && failed == 1 && !readFailure.RequiresReload,
                "Repository failure is reported separately from failed UI delivery");
            var badApply = new RulesLoadOperation(repository);
            task = Start(badApply, apply: _ => throw new IOException("Simulated UI binding failure."));
            healthy.PumpUntil(() => task.IsCompleted);
            check(badApply.State == RulesLoadState.UiUpdateFailed && badApply.RequiresReload && !badApply.IsLoading,
                "A UI application exception is terminal and leaves mutations blocked");

            var queued = new FaultContext();
            SynchronizationContext.SetSynchronizationContext(queued);
            var shutdown = new RulesLoadOperation(repository, TimeSpan.FromSeconds(2));
            task = Start(shutdown);
            Until(() => shutdown.State == RulesLoadState.AwaitingUi);
            before = applied;
            shutdown.RequestShutdown();
            Until(() => task.IsCompleted);
            queued.Drain();
            check(shutdown.State == RulesLoadState.NotApplied && applied == before,
                "Shutdown suppresses a queued result without waiting for its UI callback");

            using var blockedRepository = new BlockedRepository();
            var blocked = new RulesLoadOperation(blockedRepository);
            task = Start(blocked);
            check(blockedRepository.Entered.Wait(TimeSpan.FromSeconds(5)), "Shutdown fixture has a genuinely running worker");
            blocked.RequestShutdown();
            check(blocked.IsWorkerRunning && !task.IsCompleted, "Shutdown never abandons repository I/O still in progress");
            blockedRepository.Release.Set();
            Until(() => task.IsCompleted);
            check(blocked.State == RulesLoadState.NotApplied && blocked.WaitForWorkerAsync().IsCompleted,
                "Exit drain finishes after actual worker completion even without UI delivery");

            var noAdmissionRepository = new MemoryRepository();
            var noAdmission = new RulesLoadOperation(noAdmissionRepository);
            task = noAdmission.StartAsync(() => true, noAdmission.RequestShutdown, _ => applied++, _ => failed++, () => { });
            check(task.IsCompleted && noAdmissionRepository.Version == 0 && noAdmission.State == RulesLoadState.NotApplied,
                "Reentrant shutdown in a UI start callback cannot admit a new worker after terminal completion");

            SynchronizationContext.SetSynchronizationContext(healthy);
            var presenting = new RulesLoadOperation(repository, TimeSpan.FromMilliseconds(40));
            task = Start(presenting, apply: _ => Thread.Sleep(120));
            healthy.PumpUntil(() => task.IsCompleted);
            check(presenting.State == RulesLoadState.Completed && !presenting.RequiresReload,
                "The delivery deadline does not abandon a UI callback already in progress");

            using var presentationEntered = new ManualResetEventSlim(false);
            var racingContext = new FaultContext { ThrowOnPost = true, WaitForPresentation = presentationEntered };
            SynchronizationContext.SetSynchronizationContext(racingContext);
            var racing = new RulesLoadOperation(repository);
            Task? racingTask = null;
            racingTask = Start(racing, apply: _ =>
            {
                presentationEntered.Set();
                Until(() => racing.LastError is not null);
                check(!racingTask!.IsCompleted, "Post throwing after delivery cannot finish the drain while UI application is still running");
            });
            racingContext.PumpUntil(() => racingTask.IsCompleted);
            check(racing.State == RulesLoadState.UiUpdateFailed && racing.RequiresReload && !racing.IsLoading,
                "A concurrent Post/application failure remains terminal and read-only after the callback finishes");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void Until(Func<bool> done)
    {
        long start = Environment.TickCount64;
        while (!done())
        {
            if (Environment.TickCount64 - start > 5000) throw new TimeoutException("Dispatch fixture timed out.");
            Thread.Sleep(1);
        }
    }
    private sealed class FaultContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> work = new();
        public bool ThrowOnPost;
        public ManualResetEventSlim? WaitForPresentation;
        public override void Post(SendOrPostCallback callback, object? state)
        {
            work.Enqueue((callback, state));
            if (ThrowOnPost)
            {
                if (WaitForPresentation is { } entered && !entered.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("Presentation did not start.");
                throw new InvalidOperationException("Simulated UI dispatch failure.");
            }
        }
        public void Drain() { while (work.TryDequeue(out var item)) item.Callback(item.State); }
        public void PumpUntil(Func<bool> done)
        {
            long start = Environment.TickCount64;
            while (!done())
            {
                Drain();
                if (Environment.TickCount64 - start > 5000) throw new TimeoutException("UI fixture timed out.");
                Thread.Sleep(1);
            }
        }
    }
    private sealed class MemoryRepository : IRuleRepository
    {
        public int Version;
        public bool Fail;
        public List<OrganizationRule> Load()
        {
            if (Fail) throw new IOException("Simulated repository failure.");
            return [new() { Name = "Version " + Interlocked.Increment(ref Version) }];
        }
        public void Save(IReadOnlyCollection<OrganizationRule> rules) => throw new Exception("No writes are permitted.");
    }
    private sealed class BlockedRepository : IRuleRepository, IDisposable
    {
        public ManualResetEventSlim Entered { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);
        public List<OrganizationRule> Load()
        {
            Entered.Set();
            if (!Release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Fixture was not released.");
            return [];
        }
        public void Save(IReadOnlyCollection<OrganizationRule> rules) => throw new Exception("No writes are permitted.");
        public void Dispose() => Release.Set();
    }
}
