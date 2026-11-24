using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Sift.Data;
using Sift.Forms;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// In-memory repositories/history and empty fake watchers: no native move or user data access.
internal static class AutomaticPreparationTests
{
    public static void Run(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            TestStartResume(check);
            TestStopCapacity(check);
            TestFailures(check);
            TestRulesCoordination(check);
            TestDelivery(check);
            TestExit(check);
            TestMainIntegration(check);
            TestHandoff(check);
            TestPresentation(check);
            TestPauseBeforeFinalDelivery(check);
            TestRevisionPublication(check);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void TestStartResume(Action<bool, string> check)
    {
        using var f = new Fixture();
        f.Repository.Block = true;
        int owner = Environment.CurrentManagedThreadId;
        using var host = new Form(); _ = host.Handle;
        bool pulse = false;
        var start = f.Controller.StartAsync(true);
        Wait(() => f.Repository.Entered.IsSet);
        host.BeginInvoke((Action)(() => pulse = true)); Wait(() => pulse);
        check(f.Repository.LoadThread != owner && pulse, "Slow Rules preparation runs off UI while UI messages continue");
        check(f.Controller.IsPreparing && f.Controller.Progress.State == AutomaticState.Starting
            && f.Controller.Progress.Message.Contains("Preparing"), "Preparing is visible, never reported as Watching");
        check(f.Watcher.Starts == 0 && f.History.Opens == 0, "Read-only preparation opens no watcher or history");
        Reject(f.Controller.StartAsync(true), check, "Second Start is rejected without another worker");
        Reject(f.Controller.StartAsync(true, true), check, "Concurrent Resume is rejected without another worker");
        check(f.Repository.Reads == 1, "Rejected concurrent commands do not read Rules");
        f.Repository.Release.Set(); Pump(start);
        check(start.Result && f.Watcher.Starts == 1 && f.Controller.Progress.State == AutomaticState.Watching,
            "Prepared Start reaches the production service and fake watcher");
        check(f.Repository.LoadThread != owner && f.History.Writes == 0, "Live Rules reads remain worker-bound and no Move occurs");
        Pump(f.Controller.PauseAsync());
        check(f.Controller.CanResume && f.Watcher.Disposals == 1, "Pause safely drains the existing service");
        int before = f.Watcher.Inventories;
        var resume = f.Controller.StartAsync(true, true); Pump(resume);
        check(resume.Result && f.Watcher.Starts == 2 && f.Watcher.Inventories > before,
            "Resume with the same fingerprint creates a fresh baseline");
        Pump(f.Controller.PauseAsync()); f.Repository.Replace("changed");
        Reject(PumpDone(f.Controller.StartAsync(true, true)), check, "Changed Rules reject Resume before another watcher starts");
        check(f.Watcher.Starts == 2 && !f.Controller.CanResume, "Changed Resume requires a new explicit Start");
        check(!f.Controller.StartAsync(false).Result, "Refused confirmation never starts preparation");
    }

    private static void TestStopCapacity(Action<bool, string> check)
    {
        using var f = new Fixture(); f.Repository.Block = true;
        var start = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet);
        Pump(f.Controller.StopAsync());
        check(start.IsCompletedSuccessfully && !start.Result && !f.Controller.IsPreparing,
            "Stop invalidates a pending attempt without waiting for its disk worker");
        check(f.Controller.HasPreparationWorker, "Stop retains the real unfinished worker capacity");
        for (int i = 0; i < 8; i++)
            Reject(f.Controller.StartAsync(true), check, "Repeated Start " + i + " cannot queue a second read");
        check(f.Repository.Reads == 1 && f.Watcher.Starts == 0, "Repeated attempts create neither readers nor watchers");
        string message = f.Controller.Progress.Message;
        f.Repository.Error = new IOException("Late read failure"); f.Repository.Release.Set();
        Wait(() => !f.Controller.HasPreparationWorker); Drain();
        check(f.Controller.Progress.Message == message && f.Watcher.Starts == 0,
            "A stopped worker's late exception is observed without replacing newer status");
        f.Repository.Error = null; f.Repository.Block = false;
        var retry = f.Controller.StartAsync(true); Pump(retry);
        check(retry.Result && f.Watcher.Starts == 1, "A real completed worker releases capacity for explicit retry");
    }

    private static void TestFailures(Action<bool, string> check)
    {
        using (var f = new Fixture())
        {
            f.Repository.Error = new UnauthorizedAccessException("Injected read denial");
            Reject(PumpDone(f.Controller.StartAsync(true)), check, "Repository failure rejects Start");
            check(!f.Controller.IsPreparing && f.Watcher.Starts == 0, "Read failure leaves no permanent busy or watcher");
            f.Repository.Error = null;
            var retry = f.Controller.StartAsync(true); Pump(retry);
            check(retry.Result, "Explicit retry after repository failure succeeds");
        }
        using (var f = new Fixture())
        {
            f.Repository.InvalidFingerprint = true;
            Reject(PumpDone(f.Controller.StartAsync(true)), check, "Fingerprint normalization failure rejects Start");
            check(f.Watcher.Starts == 0 && !f.Controller.HasPreparationWorker, "Fingerprint failure releases real worker capacity without starting a watcher");
        }
        using (var f = new Fixture())
        {
            f.Repository.Block = true;
            var start = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet);
            Age(f.Controller, "Started", 31_000); PumpDone(start);
            Reject(start, check, "Preparation timeout rejects, never approves, unfinished I/O");
            check(f.Controller.HasPreparationWorker && !f.Controller.IsPreparing, "Timeout ends busy but retains unfinished worker capacity");
            Reject(f.Controller.StartAsync(true), check, "Timeout cannot admit another unfinished read");
            f.Repository.Release.Set(); Wait(() => !f.Controller.HasPreparationWorker); Drain();
            check(f.Watcher.Starts == 0, "Late success after preparation timeout cannot start a watcher");
        }
    }

    private static void TestRulesCoordination(Action<bool, string> check)
    {
        using (var f = new Fixture())
        {
            bool available = false; f.Controller.CanStartWithRules = () => available;
            Reject(f.Controller.StartAsync(true), check, "Save admission blocks Start before any read");
            Reject(f.Controller.StartAsync(true, true), check, "Save admission independently blocks Resume");
            check(f.Repository.Reads == 0, "Save rejection has no preparation side effects");
            available = true; f.Repository.Block = true;
            var start = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet);
            available = false; f.Controller.RefreshCommandAvailability();
            check(start.IsCompletedSuccessfully && !start.Result, "Save beginning invalidates preparation before disk Save or RulesChanged");
            available = true; f.Repository.Release.Set(); Wait(() => !f.Controller.HasPreparationWorker); Drain();
            check(f.Watcher.Starts == 0, "Even if Save delivery was omitted, invalidated preparation cannot restart");
        }
        foreach (bool notificationFailure in new[] { false, true })
        {
            using var f = new Fixture(); f.Repository.Block = true;
            var start = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet);
            if (notificationFailure) f.Controller.SetRulesNotificationBlock(true); else f.Controller.RulesChanged();
            f.Repository.Release.Set(); Wait(() => !f.Controller.HasPreparationWorker); Drain();
            check(start.IsCompletedSuccessfully && !start.Result && f.Watcher.Starts == 0,
                notificationFailure ? "Notification safety latch invalidates preparation" : "RulesChanged invalidates preparation");
            if (notificationFailure) Reject(f.Controller.StartAsync(true), check, "Notification safety latch independently blocks restart");
        }
        var context = new QueueContext();
        var previous = SynchronizationContext.Current;
        using (var f = new Fixture())
        {
            SynchronizationContext.SetSynchronizationContext(context);
            var start = f.Controller.StartAsync(true); Wait(() => context.Count > 0);
            // The worker's exposed repository return value is mutated only AFTER it completed.
            f.Repository.LastReturned![0].Keywords.Add("after-snapshot");
            string fingerprint = PreparedFingerprint(f.Controller);
            check(!fingerprint.Contains("after-snapshot"), "Fingerprint was serialized from an independent normalized snapshot");
            f.Repository.Replace("new disk rules");
            context.Drain(); Wait(() => context.Count > 0); context.Drain(); PumpDone(start);
            check(!start.Result && f.Watcher.Starts == 0 && f.Controller.Progress.State == AutomaticState.Faulted,
                "Service re-reads Rules and rejects a different version before watcher.Start");
        }
        SynchronizationContext.SetSynchronizationContext(previous);
    }

    private static void TestDelivery(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            using (var f = new Fixture())
            {
                var broken = new QueueContext { Throw = true };
                SynchronizationContext.SetSynchronizationContext(broken);
                Reject(PumpDone(f.Controller.StartAsync(true)), check, "Post exception becomes a terminal preparation failure");
                broken.Drain();
                check(f.Watcher.Starts == 0, "Callback enqueued before Post throws is invalidated before it can start a watcher");
                check(!f.Controller.IsPreparing && f.Watcher.Starts == 0, "Post failure cannot leave Preparing or start monitoring");
                f.Controller.SuspendForExit();
                check(f.Controller.StartAsync(true).Result == false, "Exit admission proceeds after dispatch failure");
                f.Controller.ResumeAfterCancelledExit();
            }
            using (var f = new Fixture())
            {
                var context = new QueueContext(); SynchronizationContext.SetSynchronizationContext(context);
                var start = f.Controller.StartAsync(true); Wait(() => context.Count > 0);
                Age(f.Controller, "DeliveryStarted", 11_000); PumpDone(start);
                Reject(start, check, "Accepted but undelivered callback times out without indefinite busy");
                context.Drain();
                check(f.Watcher.Starts == 0 && !f.Controller.IsPreparing, "Late callback after delivery timeout is inert");
            }
            using (var f = new Fixture())
            {
                var context = new QueueContext(); SynchronizationContext.SetSynchronizationContext(context);
                var old = f.Controller.StartAsync(true); Wait(() => context.Count > 0);
                Pump(f.Controller.StopAsync()); var fresh = f.Controller.StartAsync(true);
                context.Drain(); Wait(() => context.Count > 0); context.Drain();
                Wait(() => fresh.IsCompleted || context.Count > 0); context.Drain(); PumpDone(fresh);
                check(!old.Result && fresh.Result && f.Watcher.Starts == 1, "Old queued callback cannot replace a new attempt");
            }
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            using (var f = new Fixture())
            {
                int owner = Environment.CurrentManagedThreadId;
                f.Controller.ProgressChanged += progress => { if (Environment.CurrentManagedThreadId == owner
                    && !f.Controller.IsPreparing && progress.State == AutomaticState.Starting) throw new InvalidOperationException("Injected result observer failure"); };
                Reject(PumpDone(f.Controller.StartAsync(true)), check, "UI application/observer exception terminates the attempt");
                Pump(f.Controller.StopAsync());
                check(!f.Controller.IsPreparing && f.Controller.Progress.State == AutomaticState.Stopped, "Result-application failure still drains the started service");
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void TestExit(Action<bool, string> check)
    {
        using var f = new Fixture(); f.Repository.Block = true;
        var start = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet);
        f.Controller.SuspendForExit();
        check(start.IsCompletedSuccessfully && !start.Result && f.Controller.HasPreparationWorker,
            "Real Exit invalidates read-only preparation without draining blocked disk I/O");
        check(!f.Controller.StartAsync(true).Result, "Exit closes new Start admission");
        f.Controller.ResumeAfterCancelledExit();
        check(!f.Controller.IsClosing, "Cancelled Exit restores command admission");
        Reject(f.Controller.StartAsync(true), check, "Cancelled Exit does not release the old reader's capacity");
        f.Repository.Release.Set(); Wait(() => !f.Controller.HasPreparationWorker); Drain();
        check(f.Watcher.Starts == 0, "Cancelled Exit never resumes its old preparation");
        var next = f.Controller.StartAsync(true); Pump(next);
        check(next.Result, "After the old read completes a new explicit Start works");
        Pump(f.Controller.StopAsync());
        f.Repository.Block = true; f.Repository.Release.Reset(); f.Repository.Entered.Reset();
        var late = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet);
        Pump(f.Controller.DisposeAsync().AsTask());
        check(late.IsCompletedSuccessfully && !late.Result && f.Controller.HasPreparationWorker,
            "Dispose drains the real service but does not wait for a read-only preparation");
        f.Repository.Error = new IOException("Late after dispose"); f.Repository.Release.Set();
        Wait(() => !f.Controller.HasPreparationWorker); Drain();
        check(f.Watcher.Starts == 1, "Disposed controller observes late read errors without another watcher");
    }

    private static void TestMainIntegration(Action<bool, string> check)
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var f = new Fixture();
        bool approveExit = false;
        using var main = new MainForm(f.Repository, f.History, f.Controller, confirmUnsavedExit: () => approveExit);
        _ = main.Handle;
        var rules = (RulesControl)Field(main, "rulesControl")!; _ = rules.Handle;
        Pump((Task)typeof(RulesControl).GetMethod("LoadRules", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(rules, null)!);
        rules.SynchronizeLoadStatus();
        f.Repository.Block = true;
        var preparing = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet);
        // Invoke the actual Save handler: MainForm's existing RepositoryStateChanged link must cancel preparation.
        typeof(RulesControl).GetMethod("SaveRules", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(rules, [new List<OrganizationRule> { new() { Name = "New disk version" } }]);
        Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus();
        check(preparing.IsCompletedSuccessfully && !preparing.Result && f.Controller.HasPreparationWorker,
            "Actual MainForm Save publication invalidates blocked controller preparation");
        check(!rules.HasUnsavedChanges && f.Watcher.Starts == 0, "Actual asynchronous Rules Save completes without starting a watcher");
        f.Repository.Release.Set(); Wait(() => !f.Controller.HasPreparationWorker);
        f.Repository.Entered.Reset(); f.Repository.Release.Reset();
        var second = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet);
        var automaticControl = (AutoOrganizeControl)Field(main, "automaticControl")!;
        check(!automaticControl.HasUiOperation, "Read-only preparation is not treated as a modal dialog or shutdown drain");
        typeof(RulesControl).GetField("hasUnsavedChanges", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(rules, true);
        var exitNo = main.ConfirmExitAsync(() => false); Pump(exitNo);
        check(!exitNo.Result && rules.HasUnsavedChanges && !f.Controller.IsClosing,
            "Production Exit plus unsaved No preserves draft and reopens admission without waiting for preparation");
        check(second.IsCompletedSuccessfully && !second.Result && f.Controller.HasPreparationWorker,
            "Actual cancelled Exit never revives the invalidated reader");
        approveExit = true;
        var exitYes = main.ConfirmExitAsync(() => false); Pump(exitYes);
        check(exitYes.Result && f.Controller.IsClosing, "Production unsaved Yes continues safe shutdown admission");
        Pump(main.PrepareForExitAsync());
        check(f.Controller.HasPreparationWorker && f.Watcher.Starts == 0,
            "Production shutdown drains real services and Rules, not the abandoned read-only worker");
        f.Repository.Release.Set(); Wait(() => !f.Controller.HasPreparationWorker);
    }

    private static void TestHandoff(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            foreach (bool shutdown in new[] { false, true })
            {
                using var f = new Fixture(); var context = new QueueContext();
                SynchronizationContext.SetSynchronizationContext(context);
                var start = f.Controller.StartAsync(true); Wait(() => context.Count > 0);
                if (shutdown) f.Controller.RequestShutdown(); else Pump(f.Controller.StopAsync());
                context.Drain();
                check(start.IsCompletedSuccessfully && !start.Result && f.Watcher.Starts == 0,
                    shutdown ? "Shutdown before queued service handoff prevents watcher startup" : "Stop before queued service handoff prevents watcher startup");
            }
            using (var f = new Fixture())
            {
                var context = new QueueContext(); SynchronizationContext.SetSynchronizationContext(context);
                var start = f.Controller.StartAsync(true); Wait(() => context.Count > 0);
                context.Drain(); // Actual service worker now owns watcher/baseline lifetime.
                Pump(f.Controller.StopAsync()); context.Drain();
                check(start.IsCompletedSuccessfully && !start.Result && f.Controller.Progress.State == AutomaticState.Stopped,
                    "Stop after service handoff drains the real production session");
                check(f.Watcher.Starts <= 1 && f.Watcher.Disposals <= 1, "Handoff creates at most one watcher and never repeats startup");
            }
            using (var f = new Fixture())
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                f.Repository.BlockAtRead = 2; // First read prepares; second is the real service's security re-read.
                var start = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet);
                var stopping = f.Controller.StopAsync();
                check(!stopping.IsCompleted && start.IsCompletedSuccessfully && !start.Result,
                    "Stop after handoff invalidates UI preparation but still waits for the actual service worker");
                f.Repository.Release.Set(); Pump(stopping);
                check(f.Watcher.Starts == 0 && f.Controller.Progress.State == AutomaticState.Stopped,
                    "Cancellation during the service Rules re-read is checked again before watcher.Start");
            }
            for (int i = 0; i < 8; i++)
            {
                using var f = new Fixture(); var context = new QueueContext();
                SynchronizationContext.SetSynchronizationContext(context);
                var start = f.Controller.StartAsync(true); Wait(() => context.Count > 0);
                Age(f.Controller, "DeliveryStarted", 11_000);
                context.Drain(); Wait(() => start.IsCompleted || context.Count > 0); context.Drain();
                Wait(() => start.IsCompleted);
                bool failed = false; try { start.GetAwaiter().GetResult(); } catch (InvalidOperationException) { failed = true; }
                check(!f.Controller.IsPreparing && ((failed && f.Watcher.Starts == 0) || (start.IsCompletedSuccessfully && start.Result && f.Watcher.Starts == 1)),
                    "Delivery boundary race " + i + " accepts one terminal outcome without duplicate watcher");
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void TestPresentation(Action<bool, string> check)
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var f = new Fixture(); f.Repository.Block = true;
        using var control = new AutoOrganizeControl(f.Controller); _ = control.Handle;
        var start = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet);
        var stop = (Button)Field(control, "stop")!; Wait(() => stop.Enabled);
        check(stop.Enabled && ((Label)Field(control, "status")!).Text.Contains("Preparing"),
            "Actual Auto Organize controls display preparation and enable Stop");
        using (var tray = new TrayController(SystemIcons.Application)) // Never calls TryShow; no Explorer interaction.
        {
            tray.Update(f.Controller.Progress, false, true, false, false, f.Controller.IsPreparing);
            var toggle = (ToolStripMenuItem)Field(tray, "toggle")!;
            check(toggle.Enabled && toggle.Text == "Stop Auto Organize", "Production tray menu offers Stop during preparation");
            tray.ToggleRequested += () => { _ = f.Controller.StopAsync(); };
            toggle.PerformClick();
            check(start.IsCompletedSuccessfully && !start.Result, "Tray menu command can invalidate the same preparation");
        }
        f.Repository.Release.Set(); Wait(() => !f.Controller.HasPreparationWorker);
        f.Repository.Entered.Reset(); f.Repository.Release.Reset();
        var second = f.Controller.StartAsync(true); Wait(() => f.Repository.Entered.IsSet); Wait(() => stop.Enabled);
        stop.PerformClick();
        check(second.IsCompletedSuccessfully && !second.Result && f.Watcher.Starts == 0,
            "Production UI Stop handler cancels preparation without starting a watcher");
        f.Repository.Release.Set(); Wait(() => !f.Controller.HasPreparationWorker);
        var previous = SynchronizationContext.Current;
        try
        {
            // Controller-only Logic callers need no WinForms dispatcher or message loop.
            SynchronizationContext.SetSynchronizationContext(null);
            var headless = f.Controller.StartAsync(true);
            check(headless.Wait(TimeSpan.FromSeconds(5)) && headless.Result,
                "Headless controller callers still start without a UI context");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void TestPauseBeforeFinalDelivery(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            using var f = new Fixture();
            var start = f.Controller.StartAsync(true);
            Wait(() => context.Count > 0);
            context.DrainOne(); // Apply preparation; leave the final completion callback queued.
            Wait(() => f.Controller.Progress.State == AutomaticState.Watching);
            check(Field(f.Controller, "attempt") is not null && !f.Controller.CanResume,
                "Controller still owns the handoff before the final UI callback is applied");
            f.Repository.Replace("rules changed during queued delivery");
            // Keep the old callback queued, but let the real Pause continuation use the UI context.
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            Pump(f.Controller.PauseAsync());
            check(f.Controller.CanResume, "Pause preserves the approved session fingerprint before final UI delivery");
            var resume = f.Controller.StartAsync(true, resume: true);
            Wait(() => resume.IsCompleted);
            Reject(resume, check, "Resume rejects Rules changed during the queued delivery window");
            check(f.Watcher.Starts == 1, "Rejected Resume does not start a second watcher session");
            context.Drain();
            check(start.IsCompletedSuccessfully && !start.Result, "The original Start cannot be reported as a second successful session");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void TestRevisionPublication(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            using var f = new Fixture();
            var revisions = new ConcurrentBag<long>();
            f.Controller.ProgressChanged += progress => revisions.Add(progress.Revision);
            Parallel.For(0, 100, _ => f.Controller.RefreshCommandAvailability());
            check(revisions.Count == 100, "Concurrent controller progress publications all reach observers");
            check(revisions.Distinct().Count() == 100, "Concurrent progress payloads receive unique revisions");
            check(revisions.Max() - revisions.Min() == 99, "Progress payload revisions match the atomic publication sequence");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static string PreparedFingerprint(AutomaticOrganizationController controller)
    {
        var worker = (Task)Field(controller, "worker")!;
        var result = worker.GetType().GetProperty("Result")!.GetValue(worker)!;
        return (string)result.GetType().GetProperty("Fingerprint")!.GetValue(result)!;
    }
    private static object? Field(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static void Age(AutomaticOrganizationController controller, string name, long milliseconds)
    {
        var current = Field(controller, "attempt")!;
        current.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(current, Environment.TickCount64 - milliseconds);
    }
    private static void Reject(Task<bool> task, Action<bool, string> check, string message)
    { bool rejected = false; try { task.GetAwaiter().GetResult(); } catch (InvalidOperationException) { rejected = true; } check(rejected, message); }
    private static Task<bool> PumpDone(Task<bool> task) { Wait(() => task.IsCompleted); return task; }
    private static void Pump(Task task) { Wait(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static void Drain() { for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(5); } }
    private static void Wait(Func<bool> condition)
    {
        long start = Environment.TickCount64;
        while (!condition()) { if (Environment.TickCount64 - start > 10_000) throw new TimeoutException("Preparation fixture timed out"); Application.DoEvents(); Thread.Sleep(1); }
    }
    private sealed class QueueContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback, object?)> queue = new();
        public bool Throw;
        public int Count => queue.Count;
        public override void Post(SendOrPostCallback callback, object? state)
        { queue.Enqueue((callback, state)); if (Throw) throw new InvalidOperationException("Injected Post failure"); }
        public void Drain() { while (queue.TryDequeue(out var work)) work.Item1(work.Item2); }
        public void DrainOne() { if (queue.TryDequeue(out var work)) work.Item1(work.Item2); }
    }
    private sealed class Repository : IRuleRepository, IDisposable
    {
        public readonly ManualResetEventSlim Entered = new(), Release = new();
        public volatile bool Block;
        public volatile Exception? Error;
        public bool InvalidFingerprint;
        public int BlockAtRead;
        public int Reads, LoadThread;
        public List<OrganizationRule>? LastReturned;
        private readonly object sync = new();
        private List<OrganizationRule> rules = [new() { Name = "PDF", Extensions = ["pdf"], Keywords = ["lecture"] }];
        public List<OrganizationRule> Load()
        {
            int read = Interlocked.Increment(ref Reads); LoadThread = Environment.CurrentManagedThreadId;
            if (Block || read == BlockAtRead) { Entered.Set(); if (!Release.Wait(10_000)) throw new TimeoutException("Fixture read barrier expired"); }
            if (Error is { } error) throw error;
            lock (sync) return LastReturned = InvalidFingerprint ? [new OrganizationRule { Keywords = [null!] }] : rules.Select(RuleValues.Normalize).ToList();
        }
        public void Replace(string name) { lock (sync) rules[0].Name = name; }
        public void Save(IReadOnlyCollection<OrganizationRule> values) { lock (sync) rules = values.Select(RuleValues.Normalize).ToList(); }
        public void Dispose() { Entered.Dispose(); Release.Dispose(); }
    }
    private sealed class History : IFileHistoryRepository
    {
        public int Opens, Writes;
        public IFileHistorySession Open() { Interlocked.Increment(ref Opens); return new Lease(this); }
        private sealed class Lease(History owner) : IFileHistorySession
        {
            public IReadOnlyList<FileHistoryEntry> Entries => [];
            public void Save(FileHistoryEntry entry) { owner.Writes++; throw new InvalidOperationException("Unexpected history write"); }
            public void Dispose() { }
        }
    }
    private sealed class Watcher : IFolderWatchSource
    {
        public int Starts, Inventories, Disposals;
        public WatchDirectoryIdentity ReadIdentity() => new("memory-only", 1, 1);
        public bool HasPendingError => false;
        public IReadOnlyList<FileObservation> ReadFiles(int maximum, CancellationToken token, bool requireComplete = true)
        { token.ThrowIfCancellationRequested(); Interlocked.Increment(ref Inventories); return []; }
        public WatchSignals TakeSignals() => new(false, false, null);
        public void Start() => Interlocked.Increment(ref Starts);
        public void Dispose() => Interlocked.Increment(ref Disposals);
    }
    private sealed class Fixture : IDisposable
    {
        public readonly Repository Repository = new();
        public readonly History History = new();
        public readonly Watcher Watcher = new();
        public readonly AutomaticOrganizationController Controller;
        public Fixture()
        {
            var coordinator = new FileOperationCoordinator();
            var service = new AutomaticOrganizationService(Repository, History, coordinator, createWatcher: _ => Watcher);
            Controller = new(Repository, History, coordinator, service);
            Controller.SetFolder(Path.Combine(Path.GetTempPath(), "Sift-Preparation-Memory-" + Guid.NewGuid().ToString("N")));
        }
        public void Dispose()
        {
            Repository.Release.Set(); Wait(() => !Controller.HasPreparationWorker);
            var previous = SynchronizationContext.Current;
            try { SynchronizationContext.SetSynchronizationContext(null); Pump(Controller.DisposeAsync().AsTask()); }
            finally { SynchronizationContext.SetSynchronizationContext(previous); Repository.Dispose(); }
        }
    }
}
