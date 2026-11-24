using System.Collections.Concurrent;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// Controlled owner-context tests. No forms, disk operations or user data.
internal static class RulesLoadTests
{
    public static void Run(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        var context = new OwnerContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            using var repository = new DelayedRepository();
            SynchronizationContext.SetSynchronizationContext(null);
            var operation = new RulesLoadOperation(repository);
            SynchronizationContext.SetSynchronizationContext(context);
            check(operation.AcceptsCommands, "Construction before the UI context exists performs no I/O or context dispatch");
            int owner = Environment.CurrentManagedThreadId, callbacks = 0;
            List<OrganizationRule> displayed = [];
            Exception? failure = null;
            Task Start(Func<bool>? confirm = null) => operation.StartAsync(confirm ?? (() => true), () => { },
                rules => { check(Environment.CurrentManagedThreadId == owner, "Load result returns to its owner thread"); displayed = rules; callbacks++; },
                error => failure = error, () => { });

            var first = Start();
            check(repository.Entered.Wait(TimeSpan.FromSeconds(5)), "Repository worker entered");
            check(repository.LoadThread != owner && operation.IsLoading && !operation.AcceptsCommands && !first.IsCompleted,
                "Slow initial Load runs off the owner thread and blocks new Rules commands");
            check(ReferenceEquals(first, Start()) && repository.Loads == 1, "A second Reload joins the active operation without a second read");
            bool pulse = false;
            context.Post(_ => pulse = true, null);
            context.PumpUntil(() => pulse);
            check(!first.IsCompleted, "Owner context remains responsive while disk work is waiting");
            operation.SuspendForExit();
            var drain = operation.WaitForIdleAsync();
            check(!drain.IsCompleted && !operation.AcceptsCommands, "Exit suspends admission and asynchronously waits for the active load");
            repository.Release.Set();
            context.PumpUntil(() => first.IsCompleted);
            first.GetAwaiter().GetResult();
            check(callbacks == 1 && displayed.Single().Name == "Version 1" && repository.ExpectedVersion == 1,
                "Loaded data and repository version are reconciled before Exit can continue");
            check(!operation.AcceptsCommands && drain.IsCompleted, "Finishing Load does not reopen commands during Exit");
            var consent = new ExitConfirmationGuard();
            check(!consent.Confirm(true, () => false), "No declines unsaved exit after the load drained");
            operation.ResumeAfterCancelledExit();
            check(operation.AcceptsCommands && displayed.Single().Name == "Version 1", "Cancelled Exit restores commands and keeps the displayed rules");

            repository.Prepare(2);
            // Nested WinForms loops can change Current; delivery must use the captured owner.
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            var reload = Start();
            SynchronizationContext.SetSynchronizationContext(context);
            check(repository.Entered.Wait(TimeSpan.FromSeconds(5)), "Reload worker entered");
            repository.Release.Set();
            context.PumpUntil(() => reload.IsCompleted);
            reload.GetAwaiter().GetResult();
            check(displayed.Single().Name == "Version 2" && repository.ExpectedVersion == 2 && callbacks == 2,
                "Successful Reload updates both displayed data and expected version");
            int reads = repository.Loads;
            var cancelled = Start(() => false);
            check(cancelled.IsCompleted && repository.Loads == reads && displayed.Single().Name == "Version 2",
                "No in Reload confirmation performs no read and preserves the current data");

            repository.Prepare(3, new IOException("Simulated unreadable rules."));
            reload = Start();
            check(repository.Entered.Wait(TimeSpan.FromSeconds(5)), "Failing Reload worker entered");
            repository.Release.Set();
            context.PumpUntil(() => reload.IsCompleted);
            reload.GetAwaiter().GetResult();
            check(failure is IOException && displayed.Single().Name == "Version 2" && callbacks == 2,
                "Failed Reload reports its error without replacing the current edits");

            repository.Prepare(4);
            reload = Start();
            check(repository.Entered.Wait(TimeSpan.FromSeconds(5)), "Late completion worker entered");
            operation.RequestShutdown();
            repository.Release.Set();
            context.PumpUntil(() => reload.IsCompleted);
            reload.GetAwaiter().GetResult();
            check(repository.ExpectedVersion == 4 && callbacks == 2 && displayed.Single().Name == "Version 2",
                "Shutdown tracks the completed read but suppresses late presentation callbacks");
            operation.ResumeAfterCancelledExit();
            check(!operation.AcceptsCommands, "A shutdown session cannot save stale data or restart after late completion");
            reads = repository.Loads;
            Start();
            check(repository.Loads == reads, "Shutdown rejects another Reload");

            var nested = new RulesLoadOperation(repository);
            int nestedReads = repository.Loads;
            var no = nested.StartAsync(() =>
            {
                check(nested.IsLoading && !nested.AcceptsCommands, "Admission is closed before a modal Reload confirmation");
                nested.StartAsync(() => true, () => throw new Exception("Must not start"), _ => { }, _ => { }, () => { });
                return false;
            }, () => { }, _ => { }, _ => { }, () => { });
            check(no.IsCompleted && repository.Loads == nestedReads && nested.AcceptsCommands,
                "Reentrant Reload cannot bypass a No confirmation");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private sealed class OwnerContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> queue = new();
        public override void Post(SendOrPostCallback callback, object? state) => queue.Enqueue((callback, state));
        public void PumpUntil(Func<bool> done)
        {
            long start = Environment.TickCount64;
            while (!done())
            {
                if (Environment.TickCount64 - start > 10000) throw new TimeoutException("Owner-context test timed out.");
                if (queue.TryDequeue(out var work)) work.Callback(work.State);
                else Thread.Sleep(1);
            }
        }
    }

    private sealed class DelayedRepository : IRuleRepository, IDisposable
    {
        public ManualResetEventSlim Entered { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);
        public int Loads, LoadThread, ExpectedVersion;
        private int version = 1;
        private Exception? error;
        public void Prepare(int next, Exception? failure = null) { version = next; error = failure; Entered.Reset(); Release.Reset(); }
        public List<OrganizationRule> Load()
        {
            Interlocked.Increment(ref Loads); LoadThread = Environment.CurrentManagedThreadId; Entered.Set();
            if (!Release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Fixture was not released.");
            if (error is not null) throw error;
            ExpectedVersion = version;
            return [new() { Name = "Version " + version }];
        }
        public void Save(IReadOnlyCollection<OrganizationRule> rules) => throw new Exception("No Save is allowed in a read-only fixture.");
        public void Dispose() => Release.Set();
    }
}
