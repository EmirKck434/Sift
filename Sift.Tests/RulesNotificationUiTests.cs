using System.Collections.Concurrent;
using System.Reflection;
using Sift.Data;
using Sift.Forms;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// Hidden UI, memory-only repositories and injected consent. Never performs a native move.
internal static class RulesNotificationUiTests
{
    public static void Run(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            TestPublicationAndReload(check);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            TestExit(check);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            TestReentrantExitAfterStateFailure(check);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            TestDispatchFallback(check);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            TestMoveAdmission(check);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            TestStartedAutomaticSession(check, holdInitial: true);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            TestStartedAutomaticSession(check, holdInitial: false);
            TestDispatchBoundary(check);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void TestPublicationAndReload(Action<bool, string> check)
    {
        var repo = new MemoryRepository();
        bool discard = false;
        using var host = new Form(); using var rules = new RulesControl(repo, () => discard);
        host.Controls.Add(rules); _ = host.Handle; _ = rules.Handle;
        Pump((Task)Invoke(rules, "LoadRules")!); rules.SynchronizeLoadStatus();
        using var coordinator = new DisposableController(repo);
        rules.SetNotificationSafetyBlock = blocked =>
        {
            coordinator.Controller.SetRulesNotificationBlock(blocked);
            if (blocked) throw new IOException("Injected safety observer failure after setting the latch");
        };
        int owner = Environment.CurrentManagedThreadId, tail = 0, safety = 0;
        var order = new List<int>();
        EventHandler first = (_, _) => { order.Add(1); throw new IOException("First rule observer failed"); };
        EventHandler second = (_, _) => { order.Add(2); throw new InvalidOperationException("Second rule observer failed"); };
        EventHandler safetyObserver = (_, _) => { order.Add(3); coordinator.Controller.RulesChanged(); safety++; };
        EventHandler last = (_, _) => { order.Add(4); tail++; check(Environment.CurrentManagedThreadId == owner, "Isolated RulesChanged observers retain the UI thread"); };
        rules.RulesChanged += first; rules.RulesChanged += second; rules.RulesChanged += safetyObserver; rules.RulesChanged += last;
        Invoke(rules, "SaveRules", new List<OrganizationRule> { new() { Name = "Saved draft", Keywords = ["lecture"] } });
        Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus();
        var operation = Field<RulesLoadOperation>(rules, "loadOperation");
        check(repo.Saves == 1 && operation.SaveWorkerSucceeded && operation.State == RulesLoadState.Completed,
            "Notification failures do not rewrite a successful disk worker or UI application as a failed write");
        check(order.SequenceEqual([1, 2, 3, 4]) && safety == 1 && tail == 1,
            "Multiple failing observers cannot skip later safety and ordinary observers or reorder delivery");
        check(rules.HasNotificationFailure && rules.HasUnsavedChanges && operation.RequiresReload && !rules.CanUseSavedRules,
            "Notification uncertainty preserves the draft and a fail-closed editing barrier");
        check(rules.NotificationError.Contains("First rule observer") && rules.NotificationError.Contains("Second rule observer")
            && rules.NotificationError.Contains("Safety stop"), "Observer exceptions and fail-safe errors are exposed, not silently swallowed");
        check(Field<Label>(rules, "status").Text.Contains("may already have been saved"), "Notification warning is honest about the completed Save");
        rules.SynchronizeLoadStatus(); rules.SynchronizeLoadStatus();
        check(tail == 1 && safety == 1 && repo.Saves == 1, "Timer and Exit status reconciliation never retry successful observers or Save");
        Invoke(rules, "SaveRules", new List<OrganizationRule>());
        check(repo.Saves == 1 && !coordinator.Controller.RulesCommandsAvailable, "Uncertain notifications block writes and independent Auto Organize admission");
        foreach (bool resume in new[] { false, true })
        {
            bool denied = false;
            try { coordinator.Controller.StartAsync(true, resume).GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { denied = true; }
            check(denied, resume ? "Resume is independently rejected after safety notification failure" : "Start is independently rejected after safety notification failure");
        }
        var draft = Field<List<OrganizationRule>>(rules, "rules");
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        Pump((Task)Invoke(rules, "LoadRules")!); rules.SynchronizeLoadStatus();
        check(ReferenceEquals(draft, Field<List<OrganizationRule>>(rules, "rules")) && rules.HasNotificationFailure && rules.HasUnsavedChanges,
            "No to recovery Reload retains the draft and notification safety barrier");
        rules.RulesChanged -= first; rules.RulesChanged -= second;
        discard = true;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        Pump((Task)Invoke(rules, "LoadRules")!); rules.SynchronizeLoadStatus();
        check(!rules.HasNotificationFailure && !rules.HasUnsavedChanges && !operation.RequiresReload
            && Field<Button>(rules, "addButton").Enabled && coordinator.Controller.RulesCommandsAvailable,
            "Applied explicit Reload plus delivered safety notifications is the recovery path");
        check(Field<List<OrganizationRule>>(rules, "rules").Single().Name == "Saved draft", "Recovery reads the actual saved memory-store version");

        int stateTail = 0;
        EventHandler badState = (_, _) => { if (!rules.IsLoading) throw new IOException("End state observer failed"); };
        rules.RepositoryStateChanged += badState;
        rules.RepositoryStateChanged += (_, _) => stateTail++;
        Invoke(rules, "SaveRules", new List<OrganizationRule> { new() { Name = "Second saved draft" } });
        Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus();
        check(operation.SaveWorkerSucceeded && rules.HasNotificationFailure && rules.HasUnsavedChanges && stateTail == 2,
            "Terminal RepositoryStateChanged error cannot suppress the next observer; begin/end are distinct publications");
        int before = stateTail;
        rules.SynchronizeLoadStatus(); rules.SynchronizeLoadStatus();
        check(stateTail == before && rules.WaitForIdleAsync().IsCompletedSuccessfully && !rules.IsLoading,
            "Repeated reconciliation neither retries the state publication nor leaves busy set");
    }

    private static void TestExit(Action<bool, string> check)
    {
        var repo = new MemoryRepository(); bool approve = false; int consentCalls = 0;
        using var main = new MainForm(repo, new NoHistory(), confirmUnsavedExit: () => { consentCalls++; return approve; });
        _ = main.Handle; var rules = Field<RulesControl>(main, "rulesControl"); _ = rules.Handle;
        Pump((Task)Invoke(rules, "LoadRules")!); rules.SynchronizeLoadStatus();
        var original = Field<EventHandler?>(rules, "RulesChanged");
        EventHandler badFirst = (_, _) => throw new IOException("Earlier observer failed");
        typeof(RulesControl).GetField("RulesChanged", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(rules, Delegate.Combine(badFirst, original));
        var preview = Field<PreviewControl>(main, "previewControl");
        typeof(PreviewControl).GetProperty("IsStale")!.SetValue(preview, false);
        Invoke(rules, "SaveRules", new List<OrganizationRule> { new() { Name = "Exit draft" } });
        Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus();
        check(preview.IsStale && !Field<AutomaticOrganizationController>(main, "automatic").RulesCommandsAvailable,
            "A prior failing RulesChanged observer cannot skip the real MainForm invalidation and Auto Organize guards");
        rules.RepositoryStateChanged += (_, _) => throw new IOException("Persistent state observer error");
        var exit = main.ConfirmExitAsync(() => false); Pump(exit);
        check(!exit.GetAwaiter().GetResult() && consentCalls == 1 && !main.IsDisposed && rules.HasUnsavedChanges,
            "Actual Exit reaches injected No even with throwing notification observers and keeps the draft");
        check(!rules.CanUseSavedRules && !Field<Button>(rules, "addButton").Enabled,
            "No restores the open application without reopening unsafe Rules writes");
        exit = main.ConfirmExitAsync(() => false); Pump(exit);
        check(!exit.GetAwaiter().GetResult() && consentCalls == 2, "Repeated Exit is not trapped by the previous notification exception");
        approve = true; exit = main.ConfirmExitAsync(() => false); Pump(exit);
        check(exit.GetAwaiter().GetResult() && consentCalls == 3, "Actual Exit reaches injected Yes without bypassing consent");
        Pump(main.PrepareForExitAsync());
        check(rules.WaitForIdleAsync().IsCompleted && Field<AutomaticOrganizationController>(main, "automatic").IsClosing,
            "Real safe-exit preparation completes after notification failure without user history I/O");
    }

    private static void TestDispatchFallback(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current; var context = new QueueContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            var repo = new MemoryRepository(); using var host = new Form(); using var rules = new RulesControl(repo);
            host.Controls.Add(rules); _ = host.Handle; _ = rules.Handle;
            var load = (Task)Invoke(rules, "LoadRules")!;
            SynchronizationContext.SetSynchronizationContext(previous);
            PumpUntil(() => { context.Drain(); return load.IsCompleted; }); rules.SynchronizeLoadStatus();
            int rulesTail = 0, stateTail = 0;
            rules.RulesChanged += (_, _) => throw new IOException("Fallback rule observer");
            rules.RulesChanged += (_, _) => rulesTail++;
            rules.RepositoryStateChanged += (_, _) => { if (!rules.IsLoading) throw new IOException("Fallback state observer"); };
            rules.RepositoryStateChanged += (_, _) => stateTail++;
            context.ThrowOnPost = true;
            Invoke(rules, "SaveRules", new List<OrganizationRule> { new() { Name = "Dispatch draft" } });
            Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus();
            check(rulesTail == 1 && stateTail == 2 && rules.HasNotificationFailure && rules.HasUnsavedChanges,
                "Dispatch fallback isolates both notification groups and retains the proposed save data");
            check(!rules.IsLoading && rules.WaitForIdleAsync().IsCompletedSuccessfully && repo.Saves == 1,
                "Combined dispatch and notification failures leave a terminal nonfaulted drain, never retrying Save");
            rules.SynchronizeLoadStatus(); rules.SynchronizeLoadStatus();
            check(rulesTail == 1 && stateTail == 2, "Repeated fallback observations do not replay successful observers");
            rules.Dispose(); context.ThrowOnPost = false; context.Drain();
            check(rulesTail == 1 && stateTail == 2, "Late callback after dispose cannot publish more notifications");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void TestReentrantExitAfterStateFailure(Action<bool, string> check)
    {
        var repo = new MemoryRepository(); int prompts = 0;
        using var main = new MainForm(repo, new NoHistory(), confirmUnsavedExit: () => { prompts++; return false; });
        _ = main.Handle; var rules = Field<RulesControl>(main, "rulesControl"); _ = rules.Handle;
        Pump((Task)Invoke(rules, "LoadRules")!); rules.SynchronizeLoadStatus();
        rules.RepositoryStateChanged += (_, _) => { if (!rules.IsLoading) throw new IOException("Terminal state observer failure"); };
        rules.RepositoryStateChanged += (_, _) =>
        {
            if (rules.IsLoading) return;
            var exit = main.ConfirmExitAsync(() => false);
            check(exit.IsCompletedSuccessfully && !exit.GetAwaiter().GetResult() && prompts == 1 && rules.HasUnsavedChanges,
                "A reentrant Exit in a later observer sees dirty safety state immediately and cannot skip No consent");
        };
        Invoke(rules, "SaveRules", new List<OrganizationRule> { new() { Name = "Nested Exit draft" } });
        Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus();
        check(prompts == 1 && rules.HasNotificationFailure && !rules.CanUseSavedRules,
            "Reentrant Exit cannot cause duplicate publication or remove the notification barrier");
    }

    private static void TestMoveAdmission(Action<bool, string> check)
    {
        var repo = new MemoryRepository(); using var main = new MainForm(repo, new NoHistory());
        _ = main.Handle; var rules = Field<RulesControl>(main, "rulesControl"); _ = rules.Handle;
        Pump((Task)Invoke(rules, "LoadRules")!); rules.SynchronizeLoadStatus();
        var preview = Field<PreviewControl>(main, "previewControl");
        // A controlled ready plan, not a filesystem scan. No native operation may be reached.
        Field<List<PreviewItem>>(preview, "items").Add(new PreviewItem
        {
            Status = PreviewStatus.Planned, FileName = "fake.pdf", SourcePath = "fixture-only",
            SourceSnapshot = new FileSnapshot(0, DateTime.UnixEpoch, DateTime.UnixEpoch, "fixture-only", FileAttributes.Normal,
                new FileIdentity("fixture-only", 1, 1, 1))
        });
        typeof(PreviewControl).GetProperty("IsStale")!.SetValue(preview, false);
        preview.RefreshRuleCommandAvailability();
        check(Field<Button>(preview, "moveButton").Enabled, "The controlled plan passes normal non-stale Move button eligibility before the Rules gate closes");
        typeof(PreviewControl).GetProperty("IsMoving")!.SetValue(preview, true);
        Invoke(rules, "SaveRules", new List<OrganizationRule>());
        check(repo.Saves == 0, "An active manual Move blocks the real Save handler");
        typeof(PreviewControl).GetProperty("IsMoving")!.SetValue(preview, false);
        using var entered = new ManualResetEventSlim(false); using var release = new ManualResetEventSlim(false);
        repo.BeforeSave = () => { entered.Set(); if (!release.Wait(5000)) throw new TimeoutException("Save gate fixture not released"); };
        Invoke(rules, "SaveRules", new List<OrganizationRule> { new() { Name = "Pending draft" } });
        try
        {
            check(entered.Wait(5000) && rules.IsSaving, "Ready-plan fixture has a real pending repository Save");
            // Prove the handler predicate, not a stale plan or disabled button, rejects the request.
            Field<Button>(preview, "moveButton").Enabled = true;
            int reads = repo.Reads;
            Pump((Task)Invoke(preview, "MoveFilesAsync")!);
            check(!preview.IsStale && !preview.IsMoving && repo.Reads == reads && !preview.CanBeginMove(),
                "A non-stale eligible plan cannot enter Move while actual Save is pending");
            foreach (bool resume in new[] { false, true })
            {
                bool denied = false;
                try { Field<AutomaticOrganizationController>(main, "automatic").StartAsync(true, resume).GetAwaiter().GetResult(); }
                catch (InvalidOperationException) { denied = true; }
                check(denied && repo.Reads == reads, resume ? "Pending Save separately blocks Resume before rules I/O" : "Pending Save separately blocks Start before rules I/O");
            }
        }
        finally { release.Set(); Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus(); }
    }

    private static void TestDispatchBoundary(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                var context = new QueueContext(); SynchronizationContext.SetSynchronizationContext(context);
                var operation = new RulesLoadOperation(new MemoryRepository(), TimeSpan.FromMilliseconds(15));
                int applied = 0;
                var task = operation.StartSaveAsync([], () => { }, _ => applied++, _ => { }, () => { });
                long start = Environment.TickCount64;
                while (!context.HasWork && !task.IsCompleted)
                {
                    if (Environment.TickCount64 - start > 5000) throw new TimeoutException("No boundary callback");
                    Thread.Sleep(1);
                }
                Thread.Sleep((attempt % 3) switch { 0 => 0, 1 => 15, _ => 30 });
                context.Drain();
                while (!task.IsCompleted)
                {
                    if (Environment.TickCount64 - start > 5000) throw new TimeoutException("Boundary attempt did not drain");
                    Thread.Sleep(1);
                }
                context.Drain();
                check(operation.SaveWorkerSucceeded && !operation.IsLoading && task.IsCompletedSuccessfully
                    && ((operation.State == RulesLoadState.Completed && applied == 1 && !operation.RequiresReload)
                        || (operation.State == RulesLoadState.UiUpdateFailed && applied == 0 && operation.RequiresReload)),
                    "Boundary attempt " + attempt + ": timeout and delivery accept one consistent terminal outcome");
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void TestStartedAutomaticSession(Action<bool, string> check, bool holdInitial)
    {
        var repo = new MemoryRepository(); var history = new EmptyHistory();
        using var watcher = new ControlledWatcher(holdInitial);
        var coordinator = new FileOperationCoordinator();
        var service = new AutomaticOrganizationService(repo, history, coordinator, createWatcher: _ => watcher);
        var automatic = new AutomaticOrganizationController(repo, history, coordinator, service);
        using var host = new Form(); using var rules = new RulesControl(repo);
        host.Controls.Add(rules); _ = host.Handle; _ = rules.Handle;
        Pump((Task)Invoke(rules, "LoadRules")!); rules.SynchronizeLoadStatus();
        // This path is only a unique TEMP label. The fake watcher never opens or creates it.
        automatic.SetFolder(Path.Combine(Path.GetTempPath(), "Sift-Notification-Memory-" + Guid.NewGuid().ToString("N")));
        automatic.CanStartWithRules = () => rules.CanUseSavedRules;
        rules.SetNotificationSafetyBlock = automatic.SetRulesNotificationBlock;
        int stopObserverErrors = 0, tail = 0;
        try
        {
            var starting = automatic.StartAsync(true);
            if (holdInitial)
            {
                PumpUntil(() => watcher.InitialEntered.IsSet);
                check(watcher.InitialEntered.IsSet && !starting.IsCompleted,
                    "A real production Start is pending in the controlled initial inventory before Save");
                // Deliberately omit RulesChanged -> Stop to exercise the independent fingerprint check.
                Invoke(rules, "SaveRules", new List<OrganizationRule> { new() { Name = "New rules during initial inventory", Keywords = ["changed"] } });
                Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus();
                check(repo.Saves == 1 && !starting.IsCompleted, "Save may complete while the previously admitted Start still owns its original rules snapshot");
                watcher.ReleaseInitial.Set(); Pump(starting);
                PumpUntil(() => watcher.WasDisposed);
                check(automatic.Progress.State == AutomaticState.Faulted
                    && automatic.Progress.Events.Any(e => e.Detail.Contains("rules have changed", StringComparison.OrdinalIgnoreCase)),
                    "Without a RulesChanged callback the production session detects the changed fingerprint and stops");
            }
            else
            {
                Pump(starting);
                check(watcher.LiveEntered.Wait(5000), "A production monitoring session is waiting in a controlled live scan");
                automatic.ProgressChanged += progress =>
                {
                    if (progress.State == AutomaticState.Stopping)
                    { Interlocked.Increment(ref stopObserverErrors); throw new IOException("Injected critical-stop progress observer failure"); }
                };
                rules.RulesChanged += (_, _) => automatic.RulesChanged();
                rules.RulesChanged += (_, _) => tail++;
                Invoke(rules, "SaveRules", new List<OrganizationRule> { new() { Name = "New rules for active session" } });
                Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus();
                PumpUntil(() => watcher.WasDisposed);
                check(stopObserverErrors == 1 && tail == 1 && rules.HasNotificationFailure && !automatic.RulesCommandsAvailable,
                    "If the actual critical Stop observer throws, cancellation and the independent latch still hold and later RulesChanged observers run");
                Pump(automatic.StopAsync());
                check(!rules.IsLoading && automatic.Progress.State == AutomaticState.Stopped,
                    "A critical-stop notification exception does not strand the production monitoring worker or Rules drain");
            }
            check(history.Writes == 0 && watcher.ReadFileCount >= 1, "The controlled production monitoring test writes no history and never exposes any file to Move");
        }
        finally
        {
            watcher.ReleaseInitial.Set();
            Pump(automatic.DisposeAsync().AsTask());
            watcher.InitialEntered.Dispose(); watcher.ReleaseInitial.Dispose(); watcher.LiveEntered.Dispose();
        }
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    private static object? Invoke(object target, string name, params object?[] args) => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);
    private static void Pump(Task task) { PumpUntil(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static void PumpUntil(Func<bool> done)
    {
        long start = Environment.TickCount64;
        while (!done())
        {
            if (Environment.TickCount64 - start > 10000) throw new TimeoutException("Notification fixture timed out");
            Application.DoEvents(); Thread.Sleep(1);
        }
    }
    private sealed class QueueContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> queue = new();
        public bool ThrowOnPost;
        public bool HasWork => !queue.IsEmpty;
        public override void Post(SendOrPostCallback callback, object? state)
        {
            queue.Enqueue((callback, state));
            if (ThrowOnPost) throw new InvalidOperationException("Injected lost dispatch");
        }
        public void Drain() { while (queue.TryDequeue(out var item)) item.Callback(item.State); }
    }
    private sealed class MemoryRepository : IRuleRepository
    {
        private readonly object sync = new();
        private List<OrganizationRule> stored = [new() { Name = "Original", Keywords = ["lecture"] }];
        public int Saves, Reads;
        public Action? BeforeSave;
        public List<OrganizationRule> Load() { Interlocked.Increment(ref Reads); lock (sync) return stored.Select(RuleValues.Normalize).ToList(); }
        public void Save(IReadOnlyCollection<OrganizationRule> rules)
        { Interlocked.Increment(ref Saves); BeforeSave?.Invoke(); lock (sync) stored = rules.Select(RuleValues.Normalize).ToList(); }
    }
    private sealed class NoHistory : IFileHistoryRepository
    { public IFileHistorySession Open() => throw new InvalidOperationException("No history I/O permitted"); }
    private sealed class EmptyHistory : IFileHistoryRepository
    {
        public int Writes;
        public IFileHistorySession Open() => new Session(this);
        private sealed class Session(EmptyHistory owner) : IFileHistorySession
        {
            public IReadOnlyList<FileHistoryEntry> Entries => [];
            public void Save(FileHistoryEntry entry) { Interlocked.Increment(ref owner.Writes); throw new InvalidOperationException("No history write permitted"); }
            public void Dispose() { }
        }
    }
    private sealed class ControlledWatcher(bool holdInitial) : IFolderWatchSource
    {
        public readonly ManualResetEventSlim InitialEntered = new(false), ReleaseInitial = new(!holdInitial), LiveEntered = new(false);
        public volatile bool WasDisposed;
        public int ReadFileCount;
        public bool HasPendingError => false;
        public WatchDirectoryIdentity ReadIdentity() => new("memory-only", 1, 1);
        public WatchSignals TakeSignals() => new(false, false, null);
        public void Start() { }
        public IReadOnlyList<FileObservation> ReadFiles(int maximumFiles, CancellationToken token, bool requireComplete = true)
        {
            int read = Interlocked.Increment(ref ReadFileCount);
            if (read == 1)
            {
                InitialEntered.Set();
                if (!ReleaseInitial.Wait(5000, token)) throw new TimeoutException("Initial fixture not released");
            }
            else if (!holdInitial)
            {
                LiveEntered.Set();
                if (!token.WaitHandle.WaitOne(5000)) throw new TimeoutException("Live fixture not stopped");
                token.ThrowIfCancellationRequested();
            }
            return [];
        }
        public void Dispose() { if (WasDisposed) return; WasDisposed = true; ReleaseInitial.Set(); }
    }
    private sealed class DisposableController : IDisposable
    {
        public AutomaticOrganizationController Controller { get; }
        public DisposableController(IRuleRepository rules) => Controller = new(rules, new NoHistory(), new FileOperationCoordinator());
        public void Dispose() => Controller.RequestShutdown();
    }
}
