using System.Reflection;
using Sift.Data;
using Sift.Forms;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// Ui group only: hidden production controls, a real message pump, in-memory storage.
internal static class RulesSaveUiTests
{
    public static void Run(Action<bool, string> check)
    {
        using var repo = new UiRepository();
        using var main = new MainForm(repo, new NoHistory());
        _ = main.Handle;
        var rules = Field<RulesControl>(main, "rulesControl"); _ = rules.Handle;
        Pump((Task)Invoke(rules, "LoadRules")!);
        rules.SynchronizeLoadStatus();
        var grid = Field<DataGridView>(rules, "grid");
        grid.CurrentCell = grid.Rows[1].Cells[2];
        var id = ((OrganizationRule)grid.CurrentRow!.DataBoundItem!).Id;
        int notifications = 0; rules.RulesChanged += (_, _) => notifications++;
        repo.Prepare();
        Invoke(rules, "MoveRule", -1);
        check(repo.Entered.Wait(5000), "Actual reorder admits a background Save");
        check(rules.IsSaving && rules.HasUnsavedChanges && !Field<Button>(rules, "reload").Enabled,
            "Slow Save shows dirty state and disables Reload");
        check(Field<Label>(rules, "status").Text.Contains("Saving rules"), "Actual Rules UI shows the English saving status");
        Invoke(rules, "SaveRules", new List<OrganizationRule>());
        Invoke(rules, "ToggleRule"); Invoke(rules, "MoveRule", 1);
        var joinedReload = (Task)Invoke(rules, "LoadRules")!;
        check(repo.Saves == 1 && !joinedReload.IsCompleted, "Handler guards reject Save, toggle, reorder and Reload during Save");
        bool pulse = false; main.BeginInvoke((Action)(() => pulse = true)); PumpUntil(() => pulse);
        check(!rules.WaitForIdleAsync().IsCompleted, "Real WinForms messages run while Save is blocked");
        var automatic = Field<AutomaticOrganizationController>(main, "automatic");
        int readsBefore = repo.Reads;
        bool rejected = false;
        try { automatic.StartAsync(true).GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { rejected = true; }
        check(rejected && repo.Reads == readsBefore && !automatic.RulesCommandsAvailable,
            "Controller rejects new Start/Resume admission before reading rules while Save is active");
        var preview = Field<PreviewControl>(main, "previewControl");
        Field<Button>(preview, "moveButton").Enabled = true; // Simulate a queued/stale button event.
        Pump((Task)Invoke(preview, "MoveFilesAsync")!);
        check(!preview.CanBeginMove() && !preview.IsMoving && repo.Reads == readsBefore,
            "Manual Move handler rejects admission even if its button was incorrectly enabled");
        repo.Release.Set(); Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus();
        check(!rules.HasUnsavedChanges && !rules.IsSaving && notifications == 1 && rules.CanUseSavedRules,
            "Successful Save clears dirty state and publishes one RulesChanged on UI completion");
        check(((OrganizationRule)grid.CurrentRow!.DataBoundItem!).Id == id && grid.CurrentRow.Index == 0,
            "Async reorder keeps the moved rule selected at its new position");
        check(automatic.RulesCommandsAvailable && preview.CanBeginMove(), "Save completion restores new command admission");

        // Fail the UI binding only after the Save worker committed, not when staging the draft.
        repo.Prepare(); Invoke(rules, "ToggleRule"); check(repo.Entered.Wait(5000), "Binding failure fixture entered Save");
        var retained = Field<List<OrganizationRule>>(rules, "rules");
        EventHandler rejectBinding = (_, _) => throw new InvalidOperationException("Simulated saved-result binding failure");
        grid.DataSourceChanged += rejectBinding;
        repo.Release.Set();
        try { Pump(rules.WaitForIdleAsync()); }
        finally { grid.DataSourceChanged -= rejectBinding; }
        rules.SynchronizeLoadStatus();
        check(rules.HasUnsavedChanges && ReferenceEquals(retained, Field<List<OrganizationRule>>(rules, "rules"))
            && !rules.CanUseSavedRules && !rules.IsSaving, "A committed Save with UI binding failure retains the draft and blocks new consumers");
        check(Field<Label>(rules, "status").Text.Contains("may already have been saved"),
            "Uncertain Save UI does not falsely claim the disk write failed");
        rules.SuspendCommandsForExit(); rules.ResumeAfterCancelledExit();
        check(!Field<Button>(rules, "addButton").Enabled && Field<Button>(rules, "reload").Enabled,
            "Cancelled Exit cannot unlock an inconsistent saved result");

        // Use another clean fixture to test a storage failure without opening a discard dialog.
        using var failureRepo = new UiRepository();
        using var failureHost = new Form(); using var failureRules = new RulesControl(failureRepo);
        failureHost.Controls.Add(failureRules); _ = failureHost.Handle; _ = failureRules.Handle;
        Pump((Task)Invoke(failureRules, "LoadRules")!); failureRules.SynchronizeLoadStatus();
        var failureGrid = Field<DataGridView>(failureRules, "grid"); failureGrid.CurrentCell = failureGrid.Rows[0].Cells[2];
        failureRepo.Prepare(fail: true); Invoke(failureRules, "ToggleRule");
        check(failureRepo.Entered.Wait(5000), "Storage failure fixture entered Save");
        failureRepo.Release.Set(); Pump(failureRules.WaitForIdleAsync()); failureRules.SynchronizeLoadStatus();
        check(failureRules.HasUnsavedChanges && !failureRules.CanUseSavedRules && !Field<Button>(failureRules, "addButton").Enabled,
            "Failed Save keeps actual UI draft read-only and does not clear dirty state");
        check(!Field<Label>(failureRules, "status").Text.Contains("Saved as JSON"), "Storage failure does not leave a success status");

        using var exitRepo = new UiRepository(); using var exitMain = new MainForm(exitRepo, new NoHistory());
        _ = exitMain.Handle; var exitRules = Field<RulesControl>(exitMain, "rulesControl"); _ = exitRules.Handle;
        Pump((Task)Invoke(exitRules, "LoadRules")!); exitRules.SynchronizeLoadStatus();
        exitRepo.Prepare(); Invoke(exitRules, "SaveRules", new List<OrganizationRule>());
        check(exitRepo.Entered.Wait(5000), "Exit fixture has an active Save worker");
        var exiting = exitMain.ConfirmExitAsync(() => false);
        check(!exiting.IsCompleted && !exitRules.WaitForIdleAsync().IsCompleted, "Actual Exit waits asynchronously for Save before evaluating unsaved consent");
        exitRepo.Release.Set(); Pump(exiting);
        check(exiting.GetAwaiter().GetResult() && !exitMain.HasUnsavedRuleChanges,
            "Actual Exit sees the successfully applied Save before deciding whether consent is needed");
        Pump(exitMain.PrepareForExitAsync());
        check(exitRules.WaitForIdleAsync().IsCompleted, "Safe shutdown drains Save without accessing real history");

        using var editorRepo = new UiRepository(); using var editorMain = new MainForm(editorRepo, new NoHistory());
        _ = editorMain.Handle; var editorRules = Field<RulesControl>(editorMain, "rulesControl"); _ = editorRules.Handle;
        Pump((Task)Invoke(editorRules, "LoadRules")!); editorRules.SynchronizeLoadStatus();
        var dialogField = typeof(RulesControl).GetField("ruleDialogActive", BindingFlags.NonPublic | BindingFlags.Instance)!;
        dialogField.SetValue(editorRules, true); // Model an editor admitted before the Exit request.
        var editorExit = editorMain.ConfirmExitAsync(() => false);
        check(!editorExit.IsCompleted, "Exit waits for the admitted editor handler, even after its modal window hides");
        editorRepo.Prepare(); Invoke(editorRules, "PersistRules", new List<OrganizationRule>());
        check(editorRepo.Entered.Wait(5000), "An admitted editor starts its Save while Exit admission is closed");
        dialogField.SetValue(editorRules, false);
        bool editorPulse = false; editorMain.BeginInvoke((Action)(() => editorPulse = true)); PumpUntil(() => editorPulse);
        check(!editorExit.IsCompleted, "Exit cannot evaluate unsaved consent ahead of the admitted editor's Save");
        editorRepo.Release.Set(); Pump(editorExit);
        check(editorExit.GetAwaiter().GetResult() && !editorRules.HasUnsavedChanges,
            "Exit rechecks the Rules drain after the editor finishes and observes its applied Save");
        TestThrowingSaveDispatch(check);
    }

    private static void TestThrowingSaveDispatch(Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        var context = new FaultContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            using var repo = new UiRepository(); using var host = new Form(); using var rules = new RulesControl(repo);
            host.Controls.Add(rules); _ = host.Handle; _ = rules.Handle;
            var initial = (Task)Invoke(rules, "LoadRules")!;
            SynchronizationContext.SetSynchronizationContext(previous);
            PumpUntil(() => { context.Drain(); return initial.IsCompleted; }); rules.SynchronizeLoadStatus();
            context.ThrowOnPost = true;
            repo.Prepare(); Invoke(rules, "SaveRules", new List<OrganizationRule> { new() { Name = "Retained save draft", Keywords = ["lecture"] } });
            check(repo.Entered.Wait(5000), "Actual throwing-Post fixture has a running Save");
            repo.Release.Set(); Pump(rules.WaitForIdleAsync()); rules.SynchronizeLoadStatus();
            check(repo.Saves == 1 && rules.HasUnsavedChanges && !rules.IsSaving && !rules.CanUseSavedRules,
                "Actual Save Post failure ends busy, retains dirty state and never repeats the disk write");
            var retained = Field<List<OrganizationRule>>(rules, "rules");
            check(retained.Single().Name == "Retained save draft" && Field<Label>(rules, "status").Text.Contains("may already have been saved"),
                "Actual Post failure retains the proposed data and reports the uncertain UI outcome honestly");
            rules.SuspendCommandsForExit(); rules.ResumeAfterCancelledExit();
            check(rules.WaitForIdleAsync().IsCompletedSuccessfully && !Field<Button>(rules, "addButton").Enabled
                && Field<Button>(rules, "reload").Enabled, "Actual Save dispatch failure leaves Exit drain usable and explicit Reload available");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private sealed class FaultContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> queue = new();
        public bool ThrowOnPost;
        public override void Post(SendOrPostCallback callback, object? state)
        {
            if (ThrowOnPost) throw new InvalidOperationException("Simulated Save Post failure");
            queue.Enqueue((callback, state));
        }
        public void Drain() { while (queue.TryDequeue(out var item)) item.Callback(item.State); }
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    private static object? Invoke(object target, string name, params object?[] args) => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);
    private static void Pump(Task task) { PumpUntil(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static void PumpUntil(Func<bool> done)
    {
        long start = Environment.TickCount64;
        while (!done())
        {
            if (Environment.TickCount64 - start > 10000) throw new TimeoutException("Save UI fixture timed out");
            Application.DoEvents(); Thread.Sleep(1);
        }
    }
    private sealed class UiRepository : IRuleRepository, IDisposable
    {
        public ManualResetEventSlim Entered = new(false), Release = new(false);
        public int Saves, Reads;
        public bool Fail;
        private List<OrganizationRule> stored = [new() { Name = "First", Keywords = ["lecture"] }, new() { Name = "Second", Extensions = ["pdf"] }];
        public void Prepare(bool fail = false) { Entered.Reset(); Release.Reset(); Fail = fail; }
        public List<OrganizationRule> Load() { Interlocked.Increment(ref Reads); lock (stored) return stored.Select(RuleValues.Normalize).ToList(); }
        public void Save(IReadOnlyCollection<OrganizationRule> rules)
        {
            Interlocked.Increment(ref Saves); Entered.Set();
            if (!Release.Wait(5000)) throw new TimeoutException("UI Save was not released");
            if (Fail) throw new IOException("Simulated external rules change");
            lock (stored) { stored.Clear(); stored.AddRange(rules.Select(RuleValues.Normalize)); }
        }
        public void Dispose() { Release.Set(); Entered.Dispose(); Release.Dispose(); }
    }
    private sealed class NoHistory : IFileHistoryRepository
    {
        public IFileHistorySession Open() => throw new InvalidOperationException("No real history I/O in this fixture");
    }
}
