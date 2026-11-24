using System.Reflection;
using Sift.Data;
using Sift.Forms;
using Sift.Models;

namespace Sift.Tests;

// Ui group only. Hidden controls and in-memory repositories; no dialogs or real data.
internal static class RulesLoadUiTests
{
    public static void Run(Action<bool, string> check)
    {
        Control.CheckForIllegalCrossThreadCalls = true;
        using var repository = new DelayedUiRepository();
        using var host = new Form();
        var control = new RulesControl(repository);
        host.Controls.Add(control);
        _ = host.Handle;
        _ = control.Handle;
        int owner = Environment.CurrentManagedThreadId;
        int changes = 0;
        control.RulesChanged += (_, _) => { check(Environment.CurrentManagedThreadId == owner, "RulesChanged runs on the UI thread"); changes++; };
        var initial = Load(control);
        check(repository.Entered.Wait(TimeSpan.FromSeconds(5)) && !initial.IsCompleted, "Initial Rules load waits in a worker");
        check(repository.LoadThread != owner && control.IsLoading, "RulesControl never reads the repository on the UI thread");
        repository.Release.Set(); Pump(initial);
        var grid = Field<DataGridView>(control, "grid");
        check(grid.Rows.Count == 2 && !control.IsLoading, "Initial load binds the returned rules");
        grid.CurrentCell = grid.Rows[0].Cells[2];
        repository.Prepare();
        var reload = Load(control);
        check(repository.Entered.Wait(TimeSpan.FromSeconds(5)), "Delayed UI Reload entered");
        check(ReferenceEquals(reload, Load(control)), "UI Reload handler cannot start a second read");
        check(!Field<Button>(control, "reload").Enabled && !Field<Button>(control, "addButton").Enabled
            && !Field<Button>(control, "editButton").Enabled && !Field<Button>(control, "deleteButton").Enabled,
            "Rules toolbar visibly reports an unavailable operation while loading");
        Invoke(control, "SaveRules", new List<OrganizationRule>());
        Invoke(control, "ToggleRule");
        Invoke(control, "MoveRule", 1);
        check(repository.Saves == 0 && grid.Rows.Count == 2, "Save, toggle and reorder handlers reject commands while loading");
        bool pulse = false;
        host.BeginInvoke((Action)(() => pulse = true));
        PumpUntil(() => pulse);
        check(!reload.IsCompleted, "WinForms messages are processed while the repository remains blocked");
        control.SuspendCommandsForExit();
        var drain = control.WaitForIdleAsync();
        check(!drain.IsCompleted, "Exit observes the whole pending Rules operation");
        repository.Release.Set(); Pump(drain);
        check(!Field<Button>(control, "reload").Enabled, "Load completion does not re-enable commands held for Exit");
        Invoke(control, "SaveRules", new List<OrganizationRule>());
        check(repository.Saves == 0, "Save handler remains blocked while Exit admission is suspended");
        control.ResumeAfterCancelledExit();
        check(Field<Button>(control, "reload").Enabled && Field<Button>(control, "addButton").Enabled,
            "Cancelling Exit restores eligible Rules commands");

        repository.Prepare();
        var late = Load(control);
        check(repository.Entered.Wait(TimeSpan.FromSeconds(5)), "Dispose regression has an active repository read");
        int before = changes;
        control.Dispose();
        repository.Release.Set(); Pump(late);
        check(changes == before, "Disposed RulesControl receives no late RulesChanged notification");

        using var closingRepository = new DelayedUiRepository();
        using var main = new MainForm(closingRepository, new NoHistory());
        _ = main.Handle;
        var rules = Field<RulesControl>(main, "rulesControl");
        _ = rules.Handle;
        var loading = Load(rules);
        check(closingRepository.Entered.Wait(TimeSpan.FromSeconds(5)), "MainForm Exit regression has a delayed Rules read");
        var exit = main.ConfirmExitAsync(() => false);
        check(!exit.IsCompleted && !loading.IsCompleted, "MainForm awaits Rules before deciding unsaved Exit");
        closingRepository.Release.Set(); Pump(exit);
        check(exit.GetAwaiter().GetResult() && !main.HasUnsavedRuleChanges,
            "Exit without unsaved changes proceeds only after Rules finished");
        main.RequestShutdown();
        check(main.WaitForRulesIdleAsync().IsCompleted, "Real shutdown retains a completed Rules drain");
        TestDispatchFailureUi(check);
    }

    private static void TestDispatchFailureUi(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        var context = new UiFaultContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            var repository = new ImmediateUiRepository();
            using var host = new Form();
            using var control = new RulesControl(repository);
            host.Controls.Add(control); _ = host.Handle; _ = control.Handle;
            var initial = Load(control);
            SynchronizationContext.SetSynchronizationContext(previous);
            PumpUntil(() => { context.Drain(); return initial.IsCompleted; });
            Pump(initial);
            var grid = Field<DataGridView>(control, "grid");
            check(grid.Rows.Count == 2, "Dispatch UI fixture has a previously loaded list");
            var oldList = grid.DataSource;
            context.ThrowOnPost = true;
            var failed = Load(control);
            Pump(failed);
            control.SynchronizeLoadStatus();
            check(!control.IsLoading && !Field<Button>(control, "addButton").Enabled && Field<Button>(control, "reload").Enabled,
                "Dispatch failure ends busy while keeping mutation buttons disabled and recovery Reload enabled");
            Invoke(control, "SaveRules", new List<OrganizationRule>());
            Invoke(control, "ToggleRule"); Invoke(control, "MoveRule", 1);
            check(repository.Saves == 0 && ReferenceEquals(grid.DataSource, oldList),
                "Actual Rules handlers cannot save the old list after UI delivery failed");
            check(Field<Label>(control, "status").Text.Contains("Editing is disabled"),
                "The UI-thread status observer explains the dispatch failure");
            control.SuspendCommandsForExit();
            check(control.WaitForIdleAsync().IsCompletedSuccessfully, "RulesControl Exit drain is not faulted after dispatch failure");
            control.ResumeAfterCancelledExit();
            check(!Field<Button>(control, "addButton").Enabled && Field<Button>(control, "reload").Enabled,
                "Cancelling Exit does not remove the actual Rules stale-write barrier");
            context.ThrowOnPost = false;
            SynchronizationContext.SetSynchronizationContext(context);
            var recovered = Load(control);
            SynchronizationContext.SetSynchronizationContext(previous);
            PumpUntil(() => { context.Drain(); return recovered.IsCompleted; });
            control.SynchronizeLoadStatus();
            check(Field<Button>(control, "addButton").Enabled && grid.Rows.Count == 2,
                "A fully displayed recovery Reload restores the actual Rules toolbar");

            var retainedRules = Field<List<OrganizationRule>>(control, "rules");
            SynchronizationContext.SetSynchronizationContext(context);
            var bindingFailure = Load(control);
            SynchronizationContext.SetSynchronizationContext(previous);
            // Seed a draft marker without opening a real confirmation dialog.
            control.GetType().GetField("hasUnsavedChanges", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(control, true);
            EventHandler rejectBinding = (_, _) => throw new InvalidOperationException("Simulated grid binding failure.");
            grid.DataSourceChanged += rejectBinding;
            try { PumpUntil(() => { context.Drain(); return bindingFailure.IsCompleted; }); }
            finally { grid.DataSourceChanged -= rejectBinding; }
            control.SynchronizeLoadStatus();
            check(control.HasUnsavedChanges && ReferenceEquals(retainedRules, Field<List<OrganizationRule>>(control, "rules")),
                "A partially failed grid application preserves the previous draft and unsaved marker");
            check(!control.IsLoading && !Field<Button>(control, "addButton").Enabled,
                "A grid application exception drains safely but cannot enable stale writes");

            context.ThrowOnPost = true;
            SynchronizationContext.SetSynchronizationContext(context);
            using var main = new MainForm(new ImmediateUiRepository(), new NoHistory());
            _ = main.Handle;
            var rules = Field<RulesControl>(main, "rulesControl"); _ = rules.Handle;
            var loading = Load(rules);
            SynchronizationContext.SetSynchronizationContext(previous);
            Pump(loading);
            var exit = main.ConfirmExitAsync(() => false);
            Pump(exit);
            check(exit.GetAwaiter().GetResult(), "Actual MainForm Exit without a draft proceeds after terminal dispatch failure");
            var shutdown = main.PrepareForExitAsync();
            Pump(shutdown);
            check(main.WaitForRulesIdleAsync().IsCompleted, "Safe shutdown drains Rules without repeating the dispatch exception");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private sealed class UiFaultContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> work = new();
        public bool ThrowOnPost;
        public override void Post(SendOrPostCallback callback, object? state)
        {
            if (ThrowOnPost) throw new InvalidOperationException("Simulated broken Rules dispatcher.");
            work.Enqueue((callback, state));
        }
        public void Drain() { while (work.TryDequeue(out var item)) item.Callback(item.State); }
    }

    private sealed class ImmediateUiRepository : IRuleRepository
    {
        public int Saves;
        public List<OrganizationRule> Load() => [new() { Name = "First" }, new() { Name = "Second" }];
        public void Save(IReadOnlyCollection<OrganizationRule> rules) => Saves++;
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static object? Invoke(object target, string name, params object?[] args)
        => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static Task Load(RulesControl control) => (Task)Invoke(control, "LoadRules")!;
    private static void Pump(Task task) { PumpUntil(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static void PumpUntil(Func<bool> done)
    {
        long start = Environment.TickCount64;
        while (!done())
        {
            if (Environment.TickCount64 - start > 10000) throw new TimeoutException("Hidden UI test timed out.");
            Application.DoEvents(); Thread.Sleep(1);
        }
    }

    private sealed class DelayedUiRepository : IRuleRepository, IDisposable
    {
        public ManualResetEventSlim Entered { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);
        public int LoadThread, Saves;
        public void Prepare() { Entered.Reset(); Release.Reset(); }
        public List<OrganizationRule> Load()
        {
            LoadThread = Environment.CurrentManagedThreadId; Entered.Set();
            if (!Release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("UI fixture was not released.");
            return [new() { Name = "First" }, new() { Name = "Second" }];
        }
        public void Save(IReadOnlyCollection<OrganizationRule> rules) => Saves++;
        public void Dispose() => Release.Set();
    }
    private sealed class NoHistory : IFileHistoryRepository
    {
        public IFileHistorySession Open() => throw new InvalidOperationException("No history I/O is allowed in this fixture.");
    }
}
