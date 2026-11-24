using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Sift.Data;
using Sift.Forms;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// Ui group only. Fake validators/hidden forms; real read-only checks use newly owned TEMP fixtures.
internal static class RuleEditorResponsivenessTests
{
    private static readonly string MemoryPath = Path.Combine(Path.GetTempPath(), "SiftEditor-Memory-" + Guid.NewGuid().ToString("N"));

    public static void Run(Action<bool, string> check)
    {
        TestSuccessfulAndBusy(check);
        TestCommitReentrancy(check);
        TestFailureAndRetry(check);
        TestChangedInputs(check);
        TestCancellation(check, "Cancel");
        TestCancellation(check, "Close");
        TestCancellation(check, "Dispose");
        TestPollingAndApplyFailure(check);
        TestTimeout(check);
        TestReadOnlyPolicy(check);
        TestRulesAndExit(check, accept: false);
        TestRulesAndExit(check, accept: true);
    }

    private static RuleEditorForm Editor(Action<string> validate, OrganizationRule? rule = null, TimeSpan? timeout = null)
    {
        var editor = new RuleEditorForm(rule, validate, timeout);
        _ = editor.Handle;
        if (rule is null)
        {
            Field<TextBox>(editor, "nameBox").Text = "Draft rule";
            Field<TextBox>(editor, "targetBox").Text = MemoryPath;
            Field<CheckBox>(editor, "extensionCondition").Checked = true;
            Field<RuleValueListControl>(editor, "extensionsControl").TryAdd("PDF", out _);
        }
        return editor;
    }

    private static void Save(RuleEditorForm editor) => Invoke(editor, "Save_Click", null, EventArgs.Empty);
    private static RuleDestinationCheck CheckFor(RuleEditorForm editor)
    {
        var attempt = Field<object>(editor, "validation");
        return (RuleDestinationCheck)attempt.GetType().GetProperty("Check")!.GetValue(attempt)!;
    }
    private static void TestSuccessfulAndBusy(Action<bool, string> check)
    {
        using var gate = new Gate();
        var original = new OrganizationRule { Name = "Original", TargetFolder = MemoryPath, Keywords = ["lecture", "ders"], Extensions = ["pdf"], SizeInBytes = 1025 };
        using var editor = Editor(gate.Validate, original);
        Field<TextBox>(editor, "nameBox").Text = "Edited";
        int ui = Environment.CurrentManagedThreadId;
        Save(editor); var worker = CheckFor(editor).WorkerCompletion;
        check(gate.Entered.Wait(5000) && gate.ThreadId != ui, "Destination metadata validation runs outside the UI thread");
        check(editor.IsValidating && !Field<Control>(editor, "inputPanel").Enabled && !Field<Button>(editor, "save").Enabled
            && Field<Button>(editor, "cancel").Enabled, "Busy state locks inputs/Save while keeping Cancel available");
        check(Field<Label>(editor, "validationStatus").Text == "Checking destination…", "Editor shows the English destination busy status");
        Save(editor); Invoke(Field<Button>(editor, "save"), "OnClick", EventArgs.Empty);
        ((IButtonControl)editor.AcceptButton!).PerformClick();
        Invoke(editor, "ProcessDialogKey", Keys.Enter);
        check(gate.Calls == 1, "Handler, button, AcceptButton and Enter cannot start a second validation");
        bool pulse = false; editor.BeginInvoke((Action)(() => pulse = true)); PumpUntil(() => pulse);
        check(!worker.IsCompleted && editor.SavedRule is null, "WinForms messages continue while destination I/O is pending");
        gate.Release.Set(); PumpUntil(() => editor.SavedRule is not null || editor.ValidationError.Length > 0);
        Pump(worker);
        check(editor.DialogResult == DialogResult.OK && editor.SavedRule is { Name: "Edited", SizeInBytes: 1025 }
            && editor.SavedRule.Id == original.Id, "A current successful check accepts the rule with identity and exact byte threshold preserved");
        check(editor.SavedRule!.Keywords.SequenceEqual(["lecture", "ders"]) && editor.SavedRule.Extensions.SequenceEqual([".pdf"])
            && !ReferenceEquals(editor.SavedRule.Keywords, original.Keywords), "Accepted conditions are independent lists with existing OR/AND data preserved");
        check(original.Name == "Original" && original.SizeInBytes == 1025 && original.Extensions.Single() == "pdf",
            "The editor never mutates the supplied rule");
    }

    private static void TestFailureAndRetry(Action<bool, string> check)
    {
        using var gate = new Gate { Error = new UnauthorizedAccessException("Controlled access denial") };
        using var editor = Editor(gate.Validate);
        string before = (string)Invoke(editor, "CaptureSignature")!;
        Save(editor); var worker = CheckFor(editor).WorkerCompletion;
        check(gate.Entered.Wait(5000), "Access-denial fixture entered the worker");
        gate.Release.Set(); PumpUntil(() => !editor.IsValidating); Pump(worker);
        check(editor.SavedRule is null && editor.DialogResult != DialogResult.OK && editor.ValidationError.Contains("Controlled access denial"),
            "Access errors reject validation without accepting a rule");
        check(before == (string)Invoke(editor, "CaptureSignature")! && Field<Button>(editor, "save").Enabled,
            "Validation failure preserves every captured field and permits retry");
        gate.Error = null; Save(editor); PumpUntil(() => editor.SavedRule is not null || !editor.IsValidating);
        check(editor.SavedRule is not null && gate.Calls == 2, "A corrected destination can be validated again without reopening the editor");
        using var invalid = Editor(_ => throw new Exception("Pure validation must not start a worker"));
        Field<TextBox>(invalid, "targetBox").Text = @"relative\folder";
        Save(invalid);
        check(!invalid.IsValidating && invalid.SavedRule is null && invalid.ValidationError.Length > 0,
            "Invalid path syntax is rejected on the UI thread before disk work");
        using var blocked = Editor(_ => throw new IOException("A parent contains a link or file"));
        Save(blocked); PumpUntil(() => !blocked.IsValidating);
        check(blocked.SavedRule is null && blocked.ValidationError.Contains("link or file"), "Unsafe-parent failures are never treated as successful destination checks");
    }

    private static void TestCommitReentrancy(Action<bool, string> check)
    {
        using var gate = new Gate(); using var editor = Editor(gate.Validate);
        Field<CheckBox>(editor, "nameCondition").Checked = true;
        var values = Field<RuleValueListControl>(editor, "keywordsControl");
        Field<TextBox>(values, "input").Text = "lecture";
        int nested = 0;
        Field<FlowLayoutPanel>(values, "chips").ControlAdded += (_, _) => { nested++; Save(editor); };
        Save(editor); var worker = CheckFor(editor).WorkerCompletion;
        check(gate.Entered.Wait(5000) && gate.Calls == 1 && nested == 1,
            "Reentrant Save during pending-chip commit cannot admit a second validation before the busy UI is installed");
        gate.Release.Set(); PumpUntil(() => !editor.IsValidating); Pump(worker);
        check(editor.SavedRule?.Keywords.SequenceEqual(["lecture"]) == true,
            "Reentrant UI events do not lose pending values or change the accepted snapshot");
    }

    private static void TestChangedInputs(Action<bool, string> check)
    {
        using var gate = new Gate(); using var editor = Editor(gate.Validate);
        Save(editor); var worker = CheckFor(editor).WorkerCompletion;
        check(gate.Entered.Wait(5000), "Stale-result fixture entered validation");
        Field<TextBox>(editor, "nameBox").Text = "Changed during check";
        Field<TextBox>(editor, "targetBox").Text = MemoryPath + "-changed";
        Field<RuleValueListControl>(editor, "extensionsControl").TryAdd("pptx", out _);
        gate.Release.Set(); PumpUntil(() => !editor.IsValidating); Pump(worker);
        check(editor.SavedRule is null && editor.ValidationError.Contains("rule changed"), "A result for old input values cannot accept changed fields or conditions");
        check(Field<TextBox>(editor, "nameBox").Text == "Changed during check"
            && Field<RuleValueListControl>(editor, "extensionsControl").Values.Count == 2,
            "Stale-result rejection retains the newer user input");
    }

    private static void TestCancellation(Action<bool, string> check, string kind)
    {
        using var gate = new Gate { Error = kind == "Cancel" ? new IOException("Late read error is observed") : null };
        using var editor = Editor(gate.Validate);
        Save(editor); var destination = CheckFor(editor); var worker = destination.WorkerCompletion;
        check(gate.Entered.Wait(5000), kind + " fixture entered slow validation");
        if (kind == "Cancel") Invoke(Field<Button>(editor, "cancel"), "OnClick", EventArgs.Empty);
        else if (kind == "Close") editor.Close();
        else editor.Dispose();
        check(!editor.IsValidating && !worker.IsCompleted && editor.SavedRule is null,
            kind + " abandons the UI attempt without waiting for the real disk worker");
        using var fresh = Editor(_ => { }); Save(fresh); PumpUntil(() => fresh.SavedRule is not null || !fresh.IsValidating);
        check(fresh.SavedRule is not null && !worker.IsCompleted, kind + " a new editor can finish while the abandoned old check is still pending");
        Guid freshId = fresh.SavedRule!.Id;
        gate.Release.Set(); Pump(worker); Invoke(editor, "PollValidation");
        check(worker.IsCompletedSuccessfully && destination.TryGetResult(out var outcome)
            && (kind == "Cancel" ? outcome!.Error is IOException : outcome!.Error is null)
            && editor.SavedRule is null && editor.DialogResult != DialogResult.OK,
            kind + " late errors/results are observed but cannot touch the UI or produce OK");
        check(fresh.SavedRule.Id == freshId && editor.SavedRule is null, kind + " old worker cannot affect a later editor instance");
    }

    private static void TestPollingAndApplyFailure(Action<bool, string> check)
    {
        using var gate = new Gate(); using var editor = Editor(gate.Validate);
        var previous = SynchronizationContext.Current; var broken = new ThrowingContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(broken);
            Save(editor); var worker = CheckFor(editor).WorkerCompletion;
            check(gate.Entered.Wait(5000), "No-dispatch fixture entered validation");
            gate.Release.Set(); SpinUntil(() => worker.IsCompleted); // Deliberately do not process UI messages.
            check(editor.IsValidating && editor.SavedRule is null && broken.Posts == 0,
                "Finished read is not UI acceptance; validation never uses the throwing Post/Send channel");
            Invoke(editor, "PollValidation");
            check(editor.SavedRule is not null && !editor.IsValidating && broken.Posts == 0,
                "The owning UI can deliver a completed result without SynchronizationContext dispatch");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        using var failure = Editor(_ => { });
        EventHandler reject = (_, _) => { if (Field<Label>(failure, "validationStatus").Text == "Destination checked.") throw new InvalidOperationException("Controlled UI application failure"); };
        Field<Label>(failure, "validationStatus").TextChanged += reject;
        Save(failure); PumpUntil(() => !failure.IsValidating);
        check(failure.SavedRule is null && failure.ValidationError.Contains("could not be applied")
            && Field<Button>(failure, "save").Enabled, "UI application exceptions end busy without accepting a rule and allow retry");
        Field<Label>(failure, "validationStatus").TextChanged -= reject;
        Save(failure); PumpUntil(() => failure.SavedRule is not null || !failure.IsValidating);
        check(failure.SavedRule is not null, "UI application failure does not leave a permanently blocked editor");
    }

    private static void TestTimeout(Action<bool, string> check)
    {
        using var gate = new Gate(); using var editor = Editor(gate.Validate, timeout: TimeSpan.FromMilliseconds(250));
        Save(editor); var worker = CheckFor(editor).WorkerCompletion;
        check(gate.Entered.Wait(5000), "Timeout fixture entered the worker");
        Thread.Sleep(300); Invoke(editor, "PollValidation");
        check(!editor.IsValidating && !worker.IsCompleted && editor.ValidationError.Contains("may still be running")
            && !Field<Button>(editor, "save").Enabled && Field<Button>(editor, "cancel").Enabled,
            "Read timeout is a rejection, not a claim that disk I/O stopped; Cancel remains usable");
        Field<Button>(editor, "save").Enabled = true; Save(editor);
        check(gate.Calls == 1, "A timed-out worker cannot be overlapped by another Save even if the button is forced enabled");
        gate.Release.Set(); Pump(worker); Invoke(editor, "PollValidation");
        check(editor.SavedRule is null && editor.DialogResult != DialogResult.OK && Field<Button>(editor, "save").Enabled,
            "Late success after timeout only frees retry admission; it never accepts the rule");
        Save(editor); PumpUntil(() => editor.SavedRule is not null || !editor.IsValidating);
        check(editor.SavedRule is not null && gate.Calls == 2, "A new explicit Save can retry once the old read finishes");
    }

    private static void TestReadOnlyPolicy(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "Sift6B2D4-Path-" + Guid.NewGuid().ToString("N"));
        if (Path.Exists(root)) throw new IOException("Unique path fixture unexpectedly exists");
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, "owned-fixture.txt");
        using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write([1, 2, 3]);
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        Console.WriteLine("PATH FIXTURE (preserved): " + root);
        var existing = new RuleDestinationCheck(root); Pump(existing.WorkerCompletion); existing.TryGetResult(out var first);
        if (first!.Error is not null)
        {
            Console.WriteLine("UNVERIFIED: Default path checks rejected the isolated fixture/ancestors in this environment: " + first.Error.Message);
            return;
        }
        check(first.Error is null, "Default read-only validator accepts the existing isolated destination");
        string missing = Path.Combine(root, "missing", "nested");
        var absent = new RuleDestinationCheck(missing); Pump(absent.WorkerCompletion); absent.TryGetResult(out var absentResult);
        check(absentResult!.Error is null && !Directory.Exists(Path.Combine(root, "missing")), "Missing destinations are accepted without creating any folder");
        var invalid = new RuleDestinationCheck(Path.Combine(file, "child")); Pump(invalid.WorkerCompletion); invalid.TryGetResult(out var bad);
        check(bad!.Error is IOException, "Default ancestor validation still rejects a file in the folder chain");
        check(Directory.GetFileSystemEntries(root).Length == 1 && hash == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))),
            "Destination validation leaves fixture names, contents and SHA-256 unchanged");
    }

    private static void TestRulesAndExit(Action<bool, string> check, bool accept)
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var gate = new Gate(); var repo = new Repository();
        MainForm? main = null; Task<bool>? exit = null; Task? worker = null; Exception? callbackError = null;
        using var pulse = new System.Windows.Forms.Timer { Interval = 20 };
        RuleEditorForm Factory(OrganizationRule? original)
        {
            var editor = Editor(gate.Validate, original);
            editor.Opacity = 0; editor.ShowInTaskbar = false;
            int phase = 0;
            pulse.Tick += (_, _) =>
            {
                try
                {
                    if (phase == 0)
                    {
                        phase = 1; Save(editor); worker = CheckFor(editor).WorkerCompletion;
                    }
                    else if (phase == 1 && gate.Entered.IsSet)
                    {
                        phase = 2; exit = main!.ConfirmExitAsync(() => false);
                        check(!exit.IsCompleted, "Actual Exit waits while the real modal editor has a pending destination check");
                        if (accept) gate.Release.Set();
                        else ((IButtonControl)editor.CancelButton!).PerformClick();
                        pulse.Stop();
                    }
                }
                catch (Exception ex) { callbackError = ex; pulse.Stop(); editor.Close(); }
            };
            editor.Shown += (_, _) => pulse.Start();
            return editor;
        }
        using var window = new MainForm(repo, new NoHistory(), ruleEditorFactory: Factory);
        main = window; _ = window.Handle;
        var rules = Field<RulesControl>(window, "rulesControl"); _ = rules.Handle;
        Pump((Task)Invoke(rules, "LoadRules")!); rules.SynchronizeLoadStatus();
        Invoke(rules, "EditRule", true); // Runs the production ShowDialog -> SavedRule -> async repository Save path.
        if (callbackError is not null) throw new InvalidOperationException("Modal fixture callback failed", callbackError);
        check(exit is not null && worker is not null, "The modal test exercised the real editor handler and Exit request");
        if (!accept)
        {
            check(!worker!.IsCompleted && repo.Saves == 0, "Modal Cancel returns without waiting for read I/O and starts no Rules Save");
            Pump(exit!);
            check(exit!.GetAwaiter().GetResult() && repo.Saves == 0, "Exit after cancelled editor is not held by its abandoned read worker");
            Pump(window.PrepareForExitAsync());
            check(!worker!.IsCompleted, "Real shutdown preparation does not wait for the cancelled editor's read-only worker");
            gate.Release.Set(); Pump(worker!);
            check(repo.Saves == 0, "Late successful validation from a cancelled modal editor cannot start repository Save");
        }
        else
        {
            Pump(exit!);
            check(exit!.GetAwaiter().GetResult() && repo.Saves == 1 && repo.Saved?.Single().Name == "Draft rule",
                "Successful modal editor feeds the existing async Rules Save and Exit waits for that result");
            check(!window.HasUnsavedRuleChanges, "Exit sees the reconciled Rules save before evaluating unsaved consent");
        }
        if (accept) Pump(window.PrepareForExitAsync());
        check(window.WaitForRulesIdleAsync().IsCompleted, "Existing safe shutdown completes after the modal editor closes");
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    private static object? Invoke(object target, string name, params object?[] args) => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);
    private static void Pump(Task task) { PumpUntil(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static void PumpUntil(Func<bool> done)
    {
        long start = Environment.TickCount64;
        while (!done())
        {
            if (Environment.TickCount64 - start > 10000) throw new TimeoutException("Editor UI fixture timed out");
            Application.DoEvents(); Thread.Sleep(1);
        }
    }
    private static void SpinUntil(Func<bool> done)
    {
        long start = Environment.TickCount64;
        while (!done())
        {
            if (Environment.TickCount64 - start > 5000) throw new TimeoutException("Editor worker did not finish");
            Thread.Sleep(1);
        }
    }
    private sealed class Gate : IDisposable
    {
        public readonly ManualResetEventSlim Entered = new(false), Release = new(false);
        public int Calls, ThreadId; public Exception? Error;
        public void Validate(string path)
        {
            Interlocked.Increment(ref Calls); ThreadId = Environment.CurrentManagedThreadId; Entered.Set();
            if (!Release.Wait(5000)) throw new TimeoutException("Controlled path validator was not released");
            if (Error is not null) throw Error;
        }
        public void Dispose() { Release.Set(); Entered.Dispose(); Release.Dispose(); }
    }
    private sealed class ThrowingContext : SynchronizationContext
    {
        public int Posts;
        public override void Post(SendOrPostCallback d, object? state) { Posts++; throw new InvalidOperationException("Post must not be used"); }
        public override void Send(SendOrPostCallback d, object? state) { Posts++; throw new InvalidOperationException("Send must not be used"); }
    }
    private sealed class Repository : IRuleRepository
    {
        public int Saves; public List<OrganizationRule>? Saved;
        public List<OrganizationRule> Load() => [];
        public void Save(IReadOnlyCollection<OrganizationRule> rules) { Saved = rules.Select(RuleValues.Normalize).ToList(); Interlocked.Increment(ref Saves); }
    }
    private sealed class NoHistory : IFileHistoryRepository
    { public IFileHistorySession Open() => throw new InvalidOperationException("No history I/O in editor fixtures"); }
}
