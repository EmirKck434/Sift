using Sift.Forms;
using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static void TestUndoHistoryUi(string root)
    {
        var fixture = MoveFixture(root, "undo-ui.pdf");
        var history = files.HistoryRepository(files.HistoryPath("undo-ui-history.json"));
        CreateMoveService(history: history).Execute(Approved(fixture.SourceFolder, fixture.Item));
        bool locked = false;
        int confirmations = 0;
        int completions = 0;
        using var dialog = new FileHistoryForm(history, value => locked = value, () => completions++,
            new FileUndoService(history, files.CreateMoveStore()),
            new FileHistoryRecoveryService(files.CreateMoveStore(), path =>
            {
                files.EnsureOwnedPath(path);
                return new FileSnapshotService().Capture(path);
            }),
            _ => { confirmations++; return false; });
        dialog.CreateControl();
        var loading = (Task)Invoke(dialog, "ReloadAsync")!;
        PumpUntil(() => loading.IsCompleted);
        loading.GetAwaiter().GetResult();
        var grid = Field<DataGridView>(dialog, "grid");
        grid.CurrentCell = grid.Rows[0].Cells[1];
        grid.Rows[0].Selected = true;
        var undoing = (Task)Invoke(dialog, "UndoAsync")!;
        PumpUntil(() => undoing.IsCompleted);
        undoing.GetAwaiter().GetResult();
        Check(confirmations == 1 && completions == 0 && !locked, "Undo UI cancellation restores busy state and does not run service");
        Check(files.FileExists(fixture.Item.DestinationPath) && !files.FileExists(fixture.Item.SourcePath), "Undo UI No preserves real fixture locations");
        Check(Field<Button>(dialog, "reload").Enabled, "History reload available after cancelled confirmation");
    }

    private static void TestPreviewUi(string root)
    {
        var source = files.CreateDirectory(Path.Combine(root, "preview-ui-source")).FullName;
        files.WriteAllText(Path.Combine(source, "a.pdf"), "a");
        files.WriteAllText(Path.Combine(source, "b.txt"), "b");
        var repo = files.RuleRepository(Path.Combine(root, "preview-ui-rules.json"));
        var rule = Rule(Path.Combine(root, "preview-ui-target"));
        repo.Save([rule]);
        using var form = new MainForm(repo, files.HistoryRepository());
        form.CreateControl();
        var preview = Field<PreviewControl>(form, "previewControl");
        var grid = Field<DataGridView>(preview, "grid");
        var noSource = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        noSource.GetAwaiter().GetResult();
        Check(Field<Label>(preview, "stateLabel").Text.Contains("Choose a source folder"), "Preview UI explains missing source");
        Field<TextBox>(form, "folderPathTextBox").Text = source;
        var generation = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        PumpUntil(() => generation.IsCompleted);
        generation.GetAwaiter().GetResult();
        Check(!preview.IsStale && ((List<PreviewItem>)grid.DataSource!).Count == 2, "Preview UI creates fresh result");
        Check(Field<Label>(preview, "summaryLabel").Text.Contains("Matched: 1"), "Preview UI summary counts");
        Check(grid.AllowUserToResizeColumns, "Preview columns resizable");
        var click = new DataGridViewCellMouseEventArgs(0, -1, 0, 0, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        Invoke(preview, "Grid_ColumnHeaderMouseClick", grid, click);
        Check(((List<PreviewItem>)grid.DataSource!).First().FileName == "b.txt", "Preview column sorting descending");
        Invoke(preview, "Grid_ColumnHeaderMouseClick", grid, click);
        Check(((List<PreviewItem>)grid.DataSource!).First().FileName == "a.pdf", "Preview column sorting ascending");
        var rulesControl = Descendants(form).OfType<RulesControl>().Single();
        Invoke(rulesControl, "SaveRules", new List<OrganizationRule> { rule });
        Check(preview.IsStale && grid.DataSource is null, "Rule changes invalidate and remove old preview");
        generation = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        PumpUntil(() => generation.IsCompleted);
        Field<CheckBox>(form, "showHiddenCheckBox").Checked = true;
        Check(preview.IsStale && grid.DataSource is null, "Scan option changes invalidate preview");
        generation = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        PumpUntil(() => generation.IsCompleted);
        Field<TextBox>(form, "folderPathTextBox").Text = Path.Combine(root, "new-source");
        Check(preview.IsStale && grid.DataSource is null, "Source folder changes invalidate preview");

        using var blocking = new BlockingRuleRepository(repo);
        using var concurrent = new PreviewControl(blocking, CreateMoveService());
        concurrent.SetSource(source, new());
        var older = (Task)Invoke(concurrent, "GeneratePreviewAsync")!;
        PumpUntil(() => blocking.Started.IsSet);
        concurrent.InvalidatePreview("Kurallar değişti.");
        var newer = (Task)Invoke(concurrent, "GeneratePreviewAsync")!;
        PumpUntil(() => newer.IsCompleted);
        newer.GetAwaiter().GetResult();
        blocking.Continue.Set();
        PumpUntil(() => older.IsCompleted);
        older.GetAwaiter().GetResult();
        Check(!concurrent.IsStale && ((List<PreviewItem>)Field<DataGridView>(concurrent, "grid").DataSource!).Count == 2, "Old in-flight preview cannot overwrite new result");

        var tabs = Descendants(form).OfType<TabControl>().Single(t => t.TabPages.Cast<TabPage>().Any(p => p.Text == "Files"));
        Check(tabs.TabPages.Cast<TabPage>().Any(p => p.Text == "Preview"), "Main window includes preview tab");
        Field<TextBox>(form, "folderPathTextBox").Text = source;
        generation = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        PumpUntil(() => generation.IsCompleted);
        tabs.SelectedIndex = 2;
        Capture(form, Path.Combine(root, "preview.png"));
    }

    private static void TestMoveUi(string root)
    {
        TestMoveVersionAndInteractionUi(root);
        var fixture = MoveFixture(root);
        var repository = files.RuleRepository(Path.Combine(root, "move-ui-rules.json"));
        repository.Save([Rule(fixture.TargetFolder)]);
        var probe = new MoveStoreProbe(files.CreateMoveStore());
        int confirmations = 0;
        using var cancelled = new PreviewControl(repository, CreateMoveService(probe), message =>
        {
            confirmations++;
            Check(message.Contains("Conflicts") && message.Contains("skipped"), "Confirmation includes planned/conflict/skip counts");
            return false;
        });
        cancelled.CreateControl();
        cancelled.SetSource(fixture.SourceFolder, new());
        var moveButton = Field<Button>(cancelled, "moveButton");
        Check(!moveButton.Enabled, "Move disabled without fresh preview");
        var task = (Task)Invoke(cancelled, "GeneratePreviewAsync")!;
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        Check(moveButton.Enabled, "Verified preview enables move");
        task = (Task)Invoke(cancelled, "MoveFilesAsync")!;
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        Check(confirmations == 1 && probe.Calls == 0, "Declined confirmation never calls move service");
        Check(files.FileExists(fixture.Item.SourcePath) && !files.DirectoryExists(fixture.TargetFolder), "Declined confirmation changes no file or target folder");
        cancelled.InvalidatePreview("Test source changed.");
        task = (Task)Invoke(cancelled, "MoveFilesAsync")!;
        task.GetAwaiter().GetResult();
        Check(confirmations == 1 && !moveButton.Enabled, "Stale preview cannot request confirmation or move");

        using var changedRules = new PreviewControl(repository, CreateMoveService(probe), _ => { confirmations++; return true; });
        changedRules.CreateControl();
        changedRules.SetSource(fixture.SourceFolder, new());
        task = (Task)Invoke(changedRules, "GeneratePreviewAsync")!;
        PumpUntil(() => task.IsCompleted);
        var altered = Rule(fixture.TargetFolder);
        altered.Extensions = ["txt"];
        repository.Save([altered]);
        task = (Task)Invoke(changedRules, "MoveFilesAsync")!;
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        Check(changedRules.IsStale && confirmations == 1 && probe.Calls == 0, "External rule change invalidates plan before confirmation");

        repository.Save([Rule(fixture.TargetFolder)]);
        using var changedDuringConfirmation = new PreviewControl(repository, CreateMoveService(probe), _ =>
        {
            var changed = Rule(fixture.TargetFolder);
            changed.Name = "Changed during confirmation";
            repository.Save([changed]);
            return true;
        });
        changedDuringConfirmation.CreateControl();
        changedDuringConfirmation.SetSource(fixture.SourceFolder, new());
        task = (Task)Invoke(changedDuringConfirmation, "GeneratePreviewAsync")!;
        PumpUntil(() => task.IsCompleted);
        task = (Task)Invoke(changedDuringConfirmation, "MoveFilesAsync")!;
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        Check(changedDuringConfirmation.IsStale && probe.Calls == 0, "Rule changes during confirmation prevent move");

        repository.Save([Rule(fixture.TargetFolder)]);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var gated = new MoveStoreProbe(files.CreateMoveStore())
        {
            BeforeMove = (_, _) =>
            {
                started.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new IOException("Move test gate timed out.");
            }
        };
        using var approved = new PreviewControl(repository, CreateMoveService(gated), _ => true);
        approved.CreateControl();
        approved.SetSource(fixture.SourceFolder, new());
        task = (Task)Invoke(approved, "GeneratePreviewAsync")!;
        PumpUntil(() => task.IsCompleted);
        int completed = 0;
        approved.MoveCompleted += (_, _) => completed++;
        var first = (Task)Invoke(approved, "MoveFilesAsync")!;
        try
        {
            PumpUntil(() => started.IsSet);
            Check(approved.IsMoving && !Field<Button>(approved, "moveButton").Enabled
                && !Field<Button>(approved, "generateButton").Enabled, "Move and preview buttons disabled while moving");
            var repeated = (Task)Invoke(approved, "MoveFilesAsync")!;
            Check(repeated.IsCompleted, "Repeated move request ignored");
        }
        finally { release.Set(); }
        PumpUntil(() => first.IsCompleted);
        first.GetAwaiter().GetResult();
        Check(gated.Moves == 1 && completed == 1, "Confirmed plan executes once and signals file-list refresh");
        Check(approved.IsStale && !Field<Button>(approved, "moveButton").Enabled, "Completed plan cannot be reused");
        var rows = (List<FileMoveItem>)Field<DataGridView>(approved, "resultGrid").DataSource!;
        Check(rows.Single().Status == FileMoveStatus.Moved && rows.Single().StatusText == "Moved", "Move results visible with text status");
        TestMoveStopUi(root);
    }

    private static void TestMoveStopUi(string root)
    {
        var fixture = MoveFixture(root);
        var repository = files.RuleRepository(Path.Combine(root, "move-stop-ui-rules.json"));
        repository.Save([Rule(fixture.TargetFolder)]);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var probe = new MoveStoreProbe(files.CreateMoveStore())
        {
            BeforeMove = (_, _) =>
            {
                started.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new IOException("Stop test gate timed out.");
            }
        };
        using var preview = new PreviewControl(repository, CreateMoveService(probe), _ => true);
        preview.CreateControl();
        preview.SetSource(fixture.SourceFolder, new());
        var generation = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        PumpUntil(() => generation.IsCompleted);
        generation.GetAwaiter().GetResult();
        var movement = (Task)Invoke(preview, "MoveFilesAsync")!;
        try
        {
            PumpUntil(() => started.IsSet);
            var stop = Field<Button>(preview, "stopButton");
            Check(stop.Enabled, "Stop enabled while batch is active");
            Invoke(stop, "OnClick", EventArgs.Empty);
            Check(!stop.Enabled && Field<Label>(preview, "stateLabel").Text.Contains("cannot be cancelled"),
                "Stop is cooperative and explains completed operations cannot be undone");
        }
        finally { release.Set(); }
        PumpUntil(() => movement.IsCompleted);
        movement.GetAwaiter().GetResult();
        var rows = (List<FileMoveItem>)Field<DataGridView>(preview, "resultGrid").DataSource!;
        Check(rows.Single().Status == FileMoveStatus.Skipped && files.FileExists(fixture.Item.SourcePath),
            "Stop before commit preserves source and reports skipped");
        Check(Field<Label>(preview, "resultLabel").Text.Contains("Moved: 0")
            && Field<Label>(preview, "resultLabel").Text.Contains("Stop requested"), "Stop UI reports actual zero success only when no move committed");
    }

    private static void TestMoveVersionAndInteractionUi(string root)
    {
        var fixture = MoveFixture(root);
        var repository = files.RuleRepository(Path.Combine(root, "move-version-ui-rules.json"));
        repository.Save([Rule(fixture.TargetFolder)]);
        using var committed = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var probe = new MoveStoreProbe(files.CreateMoveStore())
        {
            AfterMove = (_, _) =>
            {
                committed.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new IOException("Move result test gate timed out.");
            }
        };
        using var preview = new PreviewControl(repository, CreateMoveService(probe), _ => true);
        preview.CreateControl();
        preview.SetSource(fixture.SourceFolder, new());
        var task = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        var movement = (Task)Invoke(preview, "MoveFilesAsync")!;
        string changedSource = files.CreateDirectory(Path.Combine(root, "move-version-new-source")).FullName;
        string stateAfterChange = "";
        string summaryAfterChange = "";
        try
        {
            PumpUntil(() => committed.IsSet);
            Check(Field<Button>(preview, "stopButton").Enabled, "Cooperative stop available during actual move batch");
            // Programatik/dış değişiklik yine de olursa eski sonuç yeni plan durumunu ezmemeli.
            preview.SetSource(changedSource, new());
            stateAfterChange = Field<Label>(preview, "stateLabel").Text;
            summaryAfterChange = Field<Label>(preview, "summaryLabel").Text;
        }
        finally { release.Set(); }
        PumpUntil(() => movement.IsCompleted);
        movement.GetAwaiter().GetResult();
        Check(preview.IsStale && Field<Label>(preview, "stateLabel").Text == stateAfterChange
            && Field<Label>(preview, "summaryLabel").Text == summaryAfterChange, "Older move completion preserves newer preview state and summary");
        Check(Field<DataGridView>(preview, "grid").DataSource is null
            && Field<Label>(preview, "sourceLabel").Text.Contains(changedSource), "Older move completion preserves new source and preview table");
        var resultRows = (List<FileMoveItem>)Field<DataGridView>(preview, "resultGrid").DataSource!;
        Check(resultRows.Single().Status == FileMoveStatus.Moved && probe.Moves == 1, "Real committed move remains visible despite invalidation and late cancellation");
        var resultLabel = Field<Label>(preview, "resultLabel");
        Check(resultLabel.Text.Contains(fixture.SourceFolder) && resultLabel.Text.Contains("earlier plan")
            && resultLabel.Text.Contains("Moved: 1"), "Old result states approved source, separate plan context and real counts");
        preview.InvalidatePreview("Another change");
        Check(((List<FileMoveItem>)Field<DataGridView>(preview, "resultGrid").DataSource!).Count == 1, "Subsequent invalidation does not erase real operation results");
        task = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        Check(!preview.IsStale && ((List<PreviewItem>)Field<DataGridView>(preview, "grid").DataSource!).Count == 0
            && ((List<FileMoveItem>)Field<DataGridView>(preview, "resultGrid").DataSource!).Count == 1, "Fresh preview and previous move results remain independent");

        using var form = new MainForm(repository, files.HistoryRepository());
        form.CreateControl();
        var tabs = Descendants(form).OfType<TabControl>().Single(t => t.TabPages.Cast<TabPage>().Any(p => p.Text == "Files"));
        tabs.SelectedIndex = 2;
        var mainPreview = Field<PreviewControl>(form, "previewControl");
        var movingProperty = typeof(PreviewControl).GetProperty(nameof(PreviewControl.IsMoving))!;
        movingProperty.SetValue(mainPreview, true);
        try
        {
            // TabPage.Enabled'e dokunmadan Selecting korumasını bağımsız sınar.
            tabs.SelectTab(0);
            Check(tabs.SelectedIndex == 2, "Selecting blocks programmatic file-tab change while moving");
            tabs.SelectTab(1);
            Check(tabs.SelectedIndex == 2, "Selecting blocks rule-tab change while moving");
        }
        finally { movingProperty.SetValue(mainPreview, false); }
        tabs.SelectTab(0);
        Check(tabs.SelectedIndex == 0, "Tab selection restored after movement");
    }

    private sealed class BlockingRuleRepository(IRuleRepository inner) : IRuleRepository, IDisposable
    {
        private int block = 1;
        public ManualResetEventSlim Started { get; } = new();
        public ManualResetEventSlim Continue { get; } = new();
        public List<OrganizationRule> Load()
        {
            if (Interlocked.Exchange(ref block, 0) == 1)
            {
                Started.Set();
                if (!Continue.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Preview test repository was not released.");
            }
            return inner.Load();
        }
        public void Save(IReadOnlyCollection<OrganizationRule> rules) => inner.Save(rules);
        public void Dispose() { Continue.Set(); Started.Dispose(); Continue.Dispose(); }
    }
}
