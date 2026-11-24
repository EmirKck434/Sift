using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Sift.Data;
using Sift.Forms;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// Ui-only regressions. All reads are fake; paths are unique TEMP labels, never opened.
internal static class RuleEditorLifecycleTests
{
    private static readonly string LabelPath = Path.Combine(Path.GetTempPath(), "Sift-Editor-Lifecycle-" + Guid.NewGuid().ToString("N"));
    public static void Run(Action<bool, string> check)
    {
        TestVeto(check, active: false, close: false, retrySave: true);
        TestVeto(check, active: true, close: false, retrySave: true);
        TestVeto(check, active: true, close: true, retrySave: false);
        TestVeto(check, active: true, close: false, retrySave: false, throwFirst: true);
        TestVeto(check, active: true, close: false, retrySave: false, reenter: true);
        TestVetoThenCancelRulesFlow(check);
        TestCapacity(check);
        TestTimeoutCapacity(check);
        TestConcurrentAdmission(check);
    }

    private static RuleEditorForm Editor(Action<string> validate, TimeSpan? timeout = null)
    {
        var editor = new RuleEditorForm(validateDestination: validate, validationTimeout: timeout);
        _ = editor.Handle;
        Field<TextBox>(editor, "nameBox").Text = "Kept draft";
        Field<TextBox>(editor, "targetBox").Text = LabelPath;
        Field<CheckBox>(editor, "extensionCondition").Checked = true;
        Field<RuleValueListControl>(editor, "extensionsControl").TryAdd("pdf", out _);
        return editor;
    }
    private static void Save(RuleEditorForm editor) => Invoke(editor, "Save_Click", null, EventArgs.Empty);
    private static RuleDestinationCheck CheckFor(RuleEditorForm editor)
    {
        var attempt = Field<object>(editor, "validation");
        return (RuleDestinationCheck)attempt.GetType().GetProperty("Check")!.GetValue(attempt)!;
    }

    private static void TestVeto(Action<bool, string> check, bool active, bool close, bool retrySave, bool throwFirst = false, bool reenter = false)
    {
        using var gate = new Gate(); using var editor = Editor(gate.Validate);
        editor.Opacity = 0; editor.ShowInTaskbar = false;
        string signature = (string)Invoke(editor, "CaptureSignature")!;
        int closings = 0, phase = 0; Exception? callbackError = null; RuleDestinationCheck? old = null, retry = null;
        using var pulse = new System.Windows.Forms.Timer { Interval = 15 };
        var deadline = Stopwatch.StartNew();
        editor.FormClosing += (_, e) =>
        {
            closings++;
            if (closings != 1) return;
            if (throwFirst) throw new IOException("Injected FormClosing error");
            e.Cancel = true;
            if (reenter) editor.Close();
        };
        pulse.Tick += (_, _) =>
        {
            try
            {
                if (deadline.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("Veto fixture did not finish");
                if (phase == 0)
                {
                    if (active) { Save(editor); old = CheckFor(editor); }
                    phase = 1;
                }
                else if (phase == 1 && (!active || gate.Entered.IsSet))
                {
                    phase = 2;
                    if (close) editor.Close(); else ((IButtonControl)editor.CancelButton!).PerformClick();
                }
                else if (phase == 2 && closings > 0 && editor.DialogResult == DialogResult.None)
                {
                    check(editor.Visible && !editor.IsDisposed && !Field<bool>(editor, "editorClosed")
                        && Field<Control>(editor, "inputPanel").Enabled && !editor.IsValidating,
                        "Veto leaves the real modal editor open, unlocked and not permanently closed");
                    check(editor.SavedRule is null && signature == (string)Invoke(editor, "CaptureSignature")!,
                        "Veto preserves every field and rejects the old accepted/cancelled result");
                    check(Field<Button>(editor, "cancel").Enabled && Field<Button>(editor, "save").Enabled == !active,
                        "Veto keeps Cancel available and gates Save only while the previous read runs");
                    if (active)
                    {
                        Save(editor);
                        check(gate.Calls == 1 && !old!.WorkerCompletion.IsCompleted,
                            "Save after veto cannot overlap the old read");
                    }
                    if (throwFirst) check(editor.ValidationError.Contains("Injected FormClosing error"), "FormClosing exceptions are reported inline and veto safely");
                    if (reenter) check(closings == 1, "Reentrant Close cannot recursively publish FormClosing or close the editor behind a veto");
                    gate.Release.Set(); phase = 3;
                }
                else if (phase == 3 && (!active || old!.WorkerCompletion.IsCompleted) && Field<Button>(editor, "save").Enabled)
                {
                    check(editor.SavedRule is null && editor.DialogResult == DialogResult.None,
                        "Late success from a vetoed attempt cannot produce OK");
                    phase = 4;
                    if (retrySave) { Save(editor); retry = CheckFor(editor); }
                    else ((IButtonControl)editor.CancelButton!).PerformClick();
                }
            }
            catch (Exception ex) { callbackError = ex; pulse.Stop(); editor.Dispose(); }
        };
        editor.Shown += (_, _) => pulse.Start();
        editor.FormClosed += (_, _) => pulse.Stop();
        DialogResult result;
        try { result = editor.ShowDialog(); }
        finally
        {
            pulse.Stop(); gate.Release.Set();
            if (old is not null) Pump(old.WorkerCompletion);
            if (retry is not null) Pump(retry.WorkerCompletion);
        }
        if (callbackError is not null) throw new InvalidOperationException("Modal veto fixture failed", callbackError);
        check(phase == 4 && closings == 2 && result == (retrySave ? DialogResult.OK : DialogResult.Cancel),
            "After veto the real modal editor can safely retry Save or close with another Cancel");
        check(retrySave ? editor.SavedRule?.Name == "Kept draft" : editor.SavedRule is null,
            "Only a new validated Save supplies an accepted rule after veto");
    }

    private static void TestCapacity(Action<bool, string> check)
    {
        using var firstGate = new Gate(); using var secondGate = new Gate { Error = new IOException("Late disposed-worker error") };
        using var thirdGate = new Gate(); using var fourthGate = new Gate();
        using var first = Editor(firstGate.Validate); using var second = Editor(secondGate.Validate);
        RuleDestinationCheck? one = null, two = null, three = null, four = null;
        try
        {
            Save(first); one = CheckFor(first); check(firstGate.Entered.Wait(5000), "First editor acquires the first global slot");
            Invoke(Field<Button>(first, "cancel"), "OnClick", EventArgs.Empty); first.Dispose();
            Save(second); two = CheckFor(second); check(secondGate.Entered.Wait(5000), "Second editor acquires the second slot while the first cancelled read is still running");
            Invoke(Field<Button>(second, "cancel"), "OnClick", EventArgs.Empty); second.Dispose();
            int rejectedCalls = 0;
            for (int i = 0; i < 24; i++)
            {
                using var denied = Editor(_ => Interlocked.Increment(ref rejectedCalls));
                string before = (string)Invoke(denied, "CaptureSignature")!;
                Save(denied);
                check(!denied.IsValidating && denied.SavedRule is null && denied.ValidationError.Contains(RuleDestinationCheck.CapacityMessage)
                    && Field<Button>(denied, "save").Enabled && Field<Button>(denied, "cancel").Enabled
                    && before == (string)Invoke(denied, "CaptureSignature")!,
                    "Full capacity rejects editor " + i + " without losing input or disabling retry/Cancel");
            }
            check(rejectedCalls == 0 && !one.WorkerCompletion.IsCompleted && !two.WorkerCompletion.IsCompleted,
                "Repeated rejected editors never run validation or release cancelled/disposed workers' slots");
            bool constructorDenied = false;
            try { _ = new RuleDestinationCheck(LabelPath, _ => rejectedCalls++); }
            catch (InvalidOperationException ex) { constructorDenied = ex.Message == RuleDestinationCheck.CapacityMessage; }
            check(constructorDenied, "The public constructor cannot bypass process capacity");
            using var responsive = Editor(_ => rejectedCalls++); Save(responsive);
            bool pulse = false; responsive.BeginInvoke((Action)(() => pulse = true)); PumpUntil(() => pulse);
            check(pulse && !responsive.IsValidating, "UI messages continue while global capacity is full");

            TestExitAtFullCapacity(check);
            firstGate.Release.Set(); Pump(one.WorkerCompletion);
            check(RuleDestinationCheck.TryStart(LabelPath, out three, thirdGate.Validate) && thirdGate.Entered.Wait(5000),
                "Completing the first real worker admits another check without any live form or UI acknowledgement");
            check(!RuleDestinationCheck.TryStart(LabelPath, out _, _ => rejectedCalls++), "Cancelled worker completion releases exactly one slot, not two");
            secondGate.Release.Set(); Pump(two.WorkerCompletion);
            check(two.WorkerCompletion.IsCompletedSuccessfully && two.TryGetResult(out var outcome) && outcome!.Error is IOException,
                "Exception after form disposal is observed as a result");
            check(RuleDestinationCheck.TryStart(LabelPath, out four, fourthGate.Validate) && fourthGate.Entered.Wait(5000),
                "A disposed worker's exception releases its slot independently of UI lifetime");
            check(!RuleDestinationCheck.TryStart(LabelPath, out _, _ => rejectedCalls++), "Exception completion also releases at most one slot");
            thirdGate.Release.Set(); fourthGate.Release.Set(); Pump(three!.WorkerCompletion); Pump(four!.WorkerCompletion);
            check(rejectedCalls == 0, "Rejected attempts do not wake later as queued validators after capacity returns");
        }
        finally
        {
            firstGate.Release.Set(); secondGate.Release.Set(); thirdGate.Release.Set(); fourthGate.Release.Set();
            foreach (var attempt in new[] { one, two, three, four }) if (attempt is not null) Pump(attempt.WorkerCompletion);
        }
    }

    private static void TestVetoThenCancelRulesFlow(Action<bool, string> check)
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var gate = new Gate(); using var pulse = new System.Windows.Forms.Timer { Interval = 15 };
        var repo = new MemoryRepository(); RuleDestinationCheck? worker = null; Exception? callbackError = null;
        RuleEditorForm Factory(OrganizationRule? original)
        {
            var editor = Editor(gate.Validate); editor.Opacity = 0; editor.ShowInTaskbar = false;
            int closings = 0, phase = 0;
            editor.FormClosing += (_, e) => { if (++closings == 1) e.Cancel = true; };
            editor.Shown += (_, _) => pulse.Start();
            pulse.Tick += (_, _) =>
            {
                try
                {
                    if (phase == 0) { phase = 1; Save(editor); worker = CheckFor(editor); }
                    else if (phase == 1 && gate.Entered.IsSet)
                    { phase = 2; ((IButtonControl)editor.CancelButton!).PerformClick(); }
                    else if (phase == 2 && closings == 1 && editor.DialogResult == DialogResult.None)
                    {
                        check(!worker!.WorkerCompletion.IsCompleted && !Field<Button>(editor, "save").Enabled
                            && Field<Button>(editor, "cancel").Enabled, "Vetoed editor can still Cancel again while its old worker runs");
                        phase = 3; pulse.Stop(); ((IButtonControl)editor.CancelButton!).PerformClick();
                    }
                }
                catch (Exception ex) { callbackError = ex; pulse.Stop(); editor.Dispose(); }
            };
            return editor;
        }
        using var owner = new MainForm(repo, new NoHistory(), ruleEditorFactory: Factory); _ = owner.Handle;
        var rules = Field<RulesControl>(owner, "rulesControl"); _ = rules.Handle;
        Pump((Task)Invoke(rules, "LoadRules")!); rules.SynchronizeLoadStatus();
        try
        {
            Invoke(rules, "EditRule", true);
            if (callbackError is not null) throw new InvalidOperationException("Veto Rules integration failed", callbackError);
            check(worker is not null && !worker.WorkerCompletion.IsCompleted && repo.Saves == 0 && !rules.HasActiveDialog,
                "Production Rules editor returns Cancel after veto without writing rules or holding its dialog gate");
            var exit = owner.ConfirmExitAsync(() => false); Pump(exit); Pump(owner.PrepareForExitAsync());
            check(exit.GetAwaiter().GetResult() && !worker!.WorkerCompletion.IsCompleted && repo.Saves == 0,
                "Real Exit preparation does not await the vetoed-then-cancelled read worker");
        }
        finally { pulse.Stop(); gate.Release.Set(); if (worker is not null) Pump(worker.WorkerCompletion); }
        check(repo.Saves == 0, "Late success from the vetoed and cancelled modal editor cannot reach repository Save");
    }

    private static void TestExitAtFullCapacity(Action<bool, string> check)
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var repo = new MemoryRepository(); using var owner = new MainForm(repo, new NoHistory()); _ = owner.Handle;
        using var editor = Editor(_ => throw new Exception("Full capacity must never invoke this validator"));
        editor.Opacity = 0; editor.ShowInTaskbar = false;
        using var pulse = new System.Windows.Forms.Timer { Interval = 15 };
        Task<bool>? exit = null; Exception? callbackError = null;
        editor.Shown += (_, _) => pulse.Start();
        pulse.Tick += (_, _) =>
        {
            pulse.Stop();
            try
            {
                Save(editor);
                check(editor.ValidationError.Contains(RuleDestinationCheck.CapacityMessage) && !editor.IsValidating,
                    "A real modal editor reports full capacity without accepting a rule");
                exit = owner.ConfirmExitAsync(() => false);
                check(!exit.IsCompleted, "Real Exit still respects the open modal editor at full capacity");
                ((IButtonControl)editor.CancelButton!).PerformClick();
            }
            catch (Exception ex) { callbackError = ex; editor.Dispose(); }
        };
        var result = editor.ShowDialog(owner);
        if (callbackError is not null) throw new InvalidOperationException("Full capacity Exit fixture failed", callbackError);
        Pump(exit!); Pump(owner.PrepareForExitAsync());
        check(result == DialogResult.Cancel && exit!.GetAwaiter().GetResult() && repo.Saves == 0,
            "Cancel and actual safe-exit preparation complete while both old read workers remain blocked");
    }

    private static void TestTimeoutCapacity(Action<bool, string> check)
    {
        using var slow = new Gate(); using var otherGate = new Gate();
        using var editor = Editor(slow.Validate, TimeSpan.FromMilliseconds(100));
        RuleDestinationCheck? first = null, second = null;
        try
        {
            Save(editor); first = CheckFor(editor); check(slow.Entered.Wait(5000), "Timeout capacity fixture starts its real worker");
            check(RuleDestinationCheck.TryStart(LabelPath, out second, otherGate.Validate) && otherGate.Entered.Wait(5000), "Timeout fixture holds both process slots");
            Thread.Sleep(150); Invoke(editor, "PollValidation");
            check(!editor.IsValidating && !RuleDestinationCheck.TryStart(LabelPath, out _, _ => { }), "UI timeout does not release capacity while disk work still runs");
            editor.Dispose();
            check(!RuleDestinationCheck.TryStart(LabelPath, out _, _ => { }), "Disposal after timeout cannot release that capacity either");
        }
        finally
        {
            slow.Release.Set(); otherGate.Release.Set();
            if (first is not null) Pump(first.WorkerCompletion);
            if (second is not null) Pump(second.WorkerCompletion);
        }
        check(RuleDestinationCheck.TryStart(LabelPath, out var after, _ => { }), "Actual completion restores admission after timeout and disposal");
        Pump(after!.WorkerCompletion);
    }

    private static void TestConcurrentAdmission(Action<bool, string> check)
    {
        using var begin = new ManualResetEventSlim(false); using var release = new ManualResetEventSlim(false);
        var accepted = new ConcurrentBag<RuleDestinationCheck>();
        int entered = 0, active = 0, maximum = 0;
        void Validate(string path)
        {
            Interlocked.Increment(ref entered);
            int current = Interlocked.Increment(ref active), previous;
            do { previous = Volatile.Read(ref maximum); if (previous >= current) break; }
            while (Interlocked.CompareExchange(ref maximum, current, previous) != previous);
            try { if (!release.Wait(8000)) throw new TimeoutException("Concurrent fixture not released"); }
            finally { Interlocked.Decrement(ref active); }
        }
        var producers = Enumerable.Range(0, 24).Select(_ => Task.Run(() =>
        {
            begin.Wait();
            if (RuleDestinationCheck.TryStart(LabelPath, out var item, Validate)) accepted.Add(item!);
        })).ToArray();
        try
        {
            begin.Set(); Pump(Task.WhenAll(producers)); PumpUntil(() => Volatile.Read(ref entered) == 2);
            check(accepted.Count == 2 && Volatile.Read(ref maximum) == 2, "Concurrent admissions accept exactly two checks across all callers");
            check(!RuleDestinationCheck.TryStart(LabelPath, out _, Validate), "Concurrent producer completion cannot over-release worker capacity");
        }
        finally { release.Set(); begin.Set(); Pump(Task.WhenAll(producers)); foreach (var attempt in accepted) Pump(attempt.WorkerCompletion); }
        check(Volatile.Read(ref active) == 0, "All concurrent fixture workers are explicitly drained before returning");
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    private static object? Invoke(object target, string name, params object?[] args) => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);
    private static void Pump(Task task) { PumpUntil(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static void PumpUntil(Func<bool> done)
    {
        long start = Environment.TickCount64;
        while (!done())
        {
            if (Environment.TickCount64 - start > 12000) throw new TimeoutException("Editor lifecycle fixture timed out");
            Application.DoEvents(); Thread.Sleep(1);
        }
    }
    private sealed class Gate : IDisposable
    {
        public readonly ManualResetEventSlim Entered = new(false), Release = new(false);
        public int Calls; public Exception? Error;
        public void Validate(string path)
        {
            Interlocked.Increment(ref Calls); Entered.Set();
            if (!Release.Wait(10000)) throw new TimeoutException("Lifecycle worker not released");
            if (Error is not null) throw Error;
        }
        public void Dispose() { Release.Set(); Entered.Dispose(); Release.Dispose(); }
    }
    private sealed class MemoryRepository : IRuleRepository
    {
        public int Saves;
        public List<OrganizationRule> Load() => [];
        public void Save(IReadOnlyCollection<OrganizationRule> rules) => Interlocked.Increment(ref Saves);
    }
    private sealed class NoHistory : IFileHistoryRepository
    { public IFileHistorySession Open() => throw new InvalidOperationException("No history I/O in lifecycle fixtures"); }
}
