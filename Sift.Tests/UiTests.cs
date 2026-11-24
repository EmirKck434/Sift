using System.Reflection;
using Sift.Forms;
using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(instance)!;

    private static object? Invoke(object instance, string name, params object?[] arguments) => instance.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(instance, arguments);

    private static void TestEditor(string root)
    {
        using var editor = new RuleEditorForm();
        Field<TextBox>(editor, "nameBox").Text = "Test kuralı";
        Field<TextBox>(editor, "targetBox").Text = root;
        Field<CheckBox>(editor, "extensionCondition").Checked = true;
        var extensions = Field<RuleValueListControl>(editor, "extensionsControl");
        Check(extensions.TryAdd("PDF", out _), "Add editor extension");
        Check(extensions.Enabled, "Condition enables input");
        Invoke(editor, "Save_Click", null, EventArgs.Empty);
        PumpUntil(() => !editor.IsValidating);
        Check(editor.SavedRule is { IsActive: true } && editor.SavedRule.Extensions.SequenceEqual([".pdf"]), "Editor creates rule");
        var original = editor.SavedRule!;
        original.SizeInBytes = 1025;
        using var edit = new RuleEditorForm(original);
        Field<TextBox>(edit, "nameBox").Text = "Yeni ad";
        Field<CheckBox>(edit, "activeBox").Checked = false;
        Invoke(edit, "Save_Click", null, EventArgs.Empty);
        PumpUntil(() => !edit.IsValidating);
        Check(edit.SavedRule?.Id == original.Id && edit.SavedRule.Name == "Yeni ad" && !edit.SavedRule.IsActive, "Editor updates same identity");
        Check(edit.SavedRule?.SizeInBytes == 1025, "Unedited byte threshold preserved");
        Check(original.Name == "Test kuralı" && original.IsActive, "Editor does not mutate original");
        var help = Field<ToolTip>(editor, "helpToolTip");
        var icons = Descendants(editor).OfType<Label>().Where(c => c.Text == "?").ToList();
        Check(icons.Count == 6 && icons.All(icon => !string.IsNullOrEmpty(help.GetToolTip(icon))), "Six help icons have tooltips");
        Check(icons.Any(icon => help.GetToolTip(icon)?.Contains("not the folder to scan") == true), "Target help distinguishes destination from source");

        using var values = new RuleValueListControl(true);
        Check(!values.TryAdd(" ", out _), "Reject empty chip");
        Check(values.TryAdd("PDF", out _), "Normalize extension chip");
        Check(!values.TryAdd(".pdf", out _), "Reject duplicate extension chip");
        Check(!values.TryAdd("pdf,pptx", out _), "Reject combined extension entry");
        Check(!values.TryAdd("..pdf", out _), "Reject invalid extension chip");
        var chips = Field<FlowLayoutPanel>(values, "chips");
        Invoke(chips.Controls[0], "OnClick", EventArgs.Empty);
        Check(values.Values.Count == 0 && chips.Controls.Count == 0, "Remove extension chip");
        using var words = new RuleValueListControl(false);
        Check(words.TryAdd(" lecture ", out _) && !words.TryAdd("LECTURE", out _), "Trim and reject duplicate keyword");
        Check(words.TryAdd("ders", out _), "Add second keyword chip");

        using var pending = new RuleEditorForm();
        Field<TextBox>(pending, "nameBox").Text = "Bekleyen giriş";
        Field<TextBox>(pending, "targetBox").Text = root;
        Field<CheckBox>(pending, "nameCondition").Checked = true;
        var keywordInput = Field<RuleValueListControl>(pending, "keywordsControl");
        Field<TextBox>(keywordInput, "input").Text = "ders";
        Invoke(pending, "Save_Click", null, EventArgs.Empty);
        PumpUntil(() => !pending.IsValidating);
        Check(pending.SavedRule!.Keywords.SequenceEqual(["ders"]), "Save commits pending keyword");
    }

    private static void TestRulesControl(string root)
    {
        var repo = files.RuleRepository(Path.Combine(root, "ui-rules.json"));
        var multiple = Rule(root);
        multiple.Keywords = ["lecture", "ders"];
        multiple.Extensions = [".pptx"];
        repo.Save([multiple]);
        using var control = new RulesControl(repo);
        using var host = new Form();
        host.Controls.Add(control);
        host.CreateControl();
        control.CreateControl();
        WaitForRulesLoad(control);
        var grid = Field<DataGridView>(control, "grid");
        Check(grid.Rows.Count == 1, "Rules grid loads JSON");
        grid.CurrentCell = grid.Rows[0].Cells[1];
        Invoke(control, "ToggleRule");
        WaitForRulesIdle(control);
        Check(!repo.Load().Single().IsActive, "Toggle persists");
        Check(repo.Load().Single().Keywords.SequenceEqual(["lecture", "ders"])
            && repo.Load().Single().Extensions.SequenceEqual([".pptx", ".pdf"]), "Toggle preserves all keyword and extension values");
        Invoke(control, "SaveRules", new List<OrganizationRule>());
        WaitForRulesIdle(control);
        Check(repo.Load().Count == 0 && grid.Rows.Count == 0, "Delete persistence refreshes UI");
    }

    private static void TestScanUi(string root)
    {
        using var form = new MainForm(files.RuleRepository(Path.Combine(root, "scan-ui-rules.json")), files.HistoryRepository());
        form.CreateControl();
        var pathBox = Field<TextBox>(form, "folderPathTextBox");
        var grid = Field<DataGridView>(form, "filesGrid");
        var hidden = Field<CheckBox>(form, "showHiddenCheckBox");
        var recursive = Field<CheckBox>(form, "includeSubfoldersCheckBox");
        Check(!hidden.Checked && !recursive.Checked, "Scan options default off");
        pathBox.Text = Path.Combine(root, "scan");
        var older = (Task)Invoke(form, "RefreshFilesAsync")!;
        var newestFolder = files.CreateDirectory(Path.Combine(root, "newest")).FullName;
        files.WriteAllText(Path.Combine(newestFolder, "newest.txt"), "newest");
        pathBox.Text = newestFolder;
        var newer = (Task)Invoke(form, "RefreshFilesAsync")!;
        PumpUntil(() => older.IsCompleted && newer.IsCompleted);
        older.GetAwaiter().GetResult();
        newer.GetAwaiter().GetResult();
        Check(((List<FileItem>)grid.DataSource!).Single().Name == "newest.txt", "Old scan cannot replace newest result");
        Check(grid.SelectedCells.Count == 0 && grid.CurrentCell is null, "No automatic grid selection");
        pathBox.Text = Path.Combine(root, "scan");
        hidden.Checked = true;
        PumpUntil(() => Field<CancellationTokenSource?>(form, "scanCancellation") is null);
        Check(((List<FileItem>)grid.DataSource!).Count == 3, "Hidden option automatically refreshes");
        recursive.Checked = true;
        PumpUntil(() => Field<CancellationTokenSource?>(form, "scanCancellation") is null);
        Check(((List<FileItem>)grid.DataSource!).Count == 5, $"Recursive option automatically refreshes: actual {((List<FileItem>)grid.DataSource!).Count}");
        Check(Field<Label>(form, "statusLabel").Text.Contains("5"), "Total count shown");
        form.Size = new Size(800, 550);
        Check(form.Controls[0].Dock == DockStyle.Fill, "Tabs fill resized window");
    }

    private static void WaitForRulesIdle(RulesControl control)
    {
        PumpUntil(() => control.WaitForIdleAsync().IsCompleted);
        control.SynchronizeLoadStatus();
    }

    private static void WaitForRulesLoad(RulesControl control)
    {
        var loading = (Task)Invoke(control, "LoadRules")!;
        PumpUntil(() => loading.IsCompleted);
        loading.GetAwaiter().GetResult();
    }

    private static void PumpUntil(Func<bool> finished)
    {
        var timeout = DateTime.UtcNow.AddSeconds(15);
        while (!finished())
        {
            if (DateTime.UtcNow > timeout) throw new TimeoutException("UI operation did not complete");
            Application.DoEvents();
            Thread.Sleep(1);
        }
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void TestSortingUi(string root)
    {
        using var form = new MainForm(files.RuleRepository(Path.Combine(root, "sort-ui-rules.json")), files.HistoryRepository());
        form.CreateControl();
        Field<List<FileItem>>(form, "currentFiles").AddRange(SortItems());
        Invoke(form, "BindSortedFiles");
        var grid = Field<DataGridView>(form, "filesGrid");
        foreach (DataGridViewColumn column in grid.Columns)
        {
            var click = new DataGridViewCellMouseEventArgs(column.Index, -1, 0, 0, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
            Invoke(form, "FilesGrid_ColumnHeaderMouseClick", grid, click);
            var first = ((List<FileItem>)grid.DataSource!).Select(f => f.Name).ToList();
            Invoke(form, "FilesGrid_ColumnHeaderMouseClick", grid, click);
            var second = ((List<FileItem>)grid.DataSource!).Select(f => f.Name).ToList();
            Check(first.SequenceEqual(second.AsEnumerable().Reverse()), column.HeaderText + " click toggles direction");
            Check(column.HeaderText.EndsWith('▲') || column.HeaderText.EndsWith('▼'), "Visible sort arrow shown");
            Check(column.HeaderCell.SortGlyphDirection == SortOrder.None, "Default sort glyph suppressed");
            Check(grid.Columns.Cast<DataGridViewColumn>().Count(c => c.HeaderText.EndsWith('▲') || c.HeaderText.EndsWith('▼')) == 1, "Only sorted column shows an arrow");
        }
        var sizeColumn = grid.Columns.Cast<DataGridViewColumn>().Single(c => c.DataPropertyName == nameof(FileItem.DisplaySize));
        var sizeClick = new DataGridViewCellMouseEventArgs(sizeColumn.Index, -1, 0, 0, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        Invoke(form, "FilesGrid_ColumnHeaderMouseClick", grid, sizeClick);
        Invoke(form, "FilesGrid_ColumnHeaderMouseClick", grid, sizeClick);
        var folder = files.CreateDirectory(Path.Combine(root, "sort-refresh")).FullName;
        files.WriteAllBytes(Path.Combine(folder, "small.pdf"), new byte[10]);
        files.WriteAllBytes(Path.Combine(folder, "large.pdf"), new byte[2000]);
        Field<TextBox>(form, "folderPathTextBox").Text = folder;
        var refresh = (Task)Invoke(form, "RefreshFilesAsync")!;
        PumpUntil(() => refresh.IsCompleted);
        refresh.GetAwaiter().GetResult();
        Check(((List<FileItem>)grid.DataSource!).First().Name == "large.pdf", "Descending size order retained after scan refresh");
        Check(sizeColumn.HeaderText == "Boyut  ▼", "Sort arrow and title retained after refresh");
        Capture(form, Path.Combine(root, "main-sorting.png"));
    }

    private static void TestEditorLayout(string root)
    {
        using var editor = new RuleEditorForm();
        Field<CheckBox>(editor, "nameCondition").Checked = true;
        var keywords = Field<RuleValueListControl>(editor, "keywordsControl");
        var extensions = Field<RuleValueListControl>(editor, "extensionsControl");
        var chips = Field<FlowLayoutPanel>(keywords, "chips");
        Capture(editor, Path.Combine(root, "editor-empty.png"));
        int emptyHeight = keywords.Height;
        keywords.TryAdd("lecture", out _);
        Capture(editor, Path.Combine(root, "editor-one.png"));
        int oneHeight = keywords.Height;
        Check(oneHeight > emptyHeight, $"First chip expands editor: {emptyHeight} -> {oneHeight}");
        for (int i = 0; i < 18; i++) keywords.TryAdd("ders-" + i, out _);
        Capture(editor, Path.Combine(root, "editor-many.png"));
        Check(keywords.Height > oneHeight, "Wrapped chips increase height");
        Check(chips.Controls.Cast<Control>().Select(c => c.Top).Distinct().Count() > 1, "Chips wrap into multiple rows");
        Check(extensions.Top >= keywords.Bottom, "Keyword and extension sections do not overlap");
        Check(keywords.Height == chips.Bottom, "No blank space below wrapped chips");
        Check(extensions.Top - keywords.Bottom <= 16, "Compact gap between keyword and extension sections");
        while (chips.Controls.Count > 0) Invoke(chips.Controls[0], "OnClick", EventArgs.Empty);
        Capture(editor, Path.Combine(root, "editor-removed.png"));
        Check(keywords.Height == emptyHeight, $"Removing all chips restores compact height: {keywords.Height} vs {emptyHeight}");
        Check(Field<Label>(keywords, "errorLabel").Text.Length == 0, "No empty error message area");
        for (int i = 0; i < 30; i++) keywords.TryAdd("lecture-" + i, out _);
        editor.Size = editor.MinimumSize;
        Capture(editor, Path.Combine(root, "editor-small.png"));
        var save = (Button)editor.AcceptButton!;
        var cancel = (Button)editor.CancelButton!;
        var saveBounds = editor.RectangleToClient(save.Parent!.RectangleToScreen(save.Bounds));
        var cancelBounds = editor.RectangleToClient(cancel.Parent!.RectangleToScreen(cancel.Bounds));
        Check(editor.ClientRectangle.Contains(saveBounds) && editor.ClientRectangle.Contains(cancelBounds), "Save and cancel remain inside small window");
        var viewport = Descendants(editor).OfType<Panel>().Single(p => p.GetType() == typeof(Panel) && p.AutoScroll);
        Check(viewport.VerticalScroll.Visible, "Long content scrolls inside small editor");
        Check(Descendants(editor).OfType<HelpIcon>().Count() == 6, "Six round help icons retained");
    }

    private static void TestLegacyEditor(string root)
    {
        var path = Path.Combine(root, "legacy.json");
        var id = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new[] { new
        {
            Id = id, Name = "Eski kural", TargetFolder = root, IsActive = false,
            NameContains = "dekont", Extension = "PDF", SizeInBytes = 1025,
            SizeComparison = 0, ModifiedDate = new DateTime(2026, 1, 1), DateComparison = 1
        } });
        files.WriteAllText(path, json);
        var repo = files.RuleRepository(path);
        var loaded = repo.Load().Single();
        Check(loaded.Id == id && !loaded.IsActive && loaded.SizeInBytes == 1025 && loaded.ModifiedDate == new DateTime(2026, 1, 1), "Legacy metadata preserved");
        Check(loaded.Keywords.SequenceEqual(["dekont"]) && loaded.Extensions.SequenceEqual([".pdf"]), "Legacy fields migrated to lists");
        Check(files.ReadAllText(path) == json, "Loading legacy JSON does not rewrite file");
        using var editor = new RuleEditorForm(loaded);
        Field<RuleValueListControl>(editor, "keywordsControl").TryAdd("lecture", out _);
        Field<RuleValueListControl>(editor, "extensionsControl").TryAdd("pptx", out _);
        Invoke(editor, "Save_Click", null, EventArgs.Empty);
        PumpUntil(() => !editor.IsValidating);
        repo.Save([editor.SavedRule!]);
        loaded = repo.Load().Single();
        Check(loaded.Id == id && loaded.Keywords.Count == 2 && loaded.Extensions.Count == 2, "Edit legacy rule and reload preserves all values");
        using var document = JsonDocument.Parse(files.ReadAllText(path));
        Check(!document.RootElement[0].TryGetProperty("NameContains", out _) && !document.RootElement[0].TryGetProperty("Extension", out _), "New JSON uses lists only");
        var mixed = Rule(root);
        mixed.Keywords = ["ders"];
        mixed.NameContains = "lecture";
        mixed.Extensions = [".PDF", "pptx"];
        repo.Save([mixed]);
        Check(repo.Load().Single().Extensions.SequenceEqual([".pdf", ".pptx"]), "Mixed schema merges and deduplicates extensions");
        Check(repo.Load().Single().Keywords.SequenceEqual(["ders", "lecture"]), "Mixed schema preserves both keyword fields");
        using var removalEditor = new RuleEditorForm(repo.Load().Single());
        var keywordValues = Field<RuleValueListControl>(removalEditor, "keywordsControl");
        var keywordChips = Field<FlowLayoutPanel>(keywordValues, "chips");
        Invoke(keywordChips.Controls[0], "OnClick", EventArgs.Empty);
        Invoke(removalEditor, "Save_Click", null, EventArgs.Empty);
        PumpUntil(() => !removalEditor.IsValidating);
        repo.Save([removalEditor.SavedRule!]);
        Check(repo.Load().Single().Keywords.SequenceEqual(["lecture"]), "Removing one keyword persists and retains other keywords");
    }

    private static void TestRulePriority(string root)
    {
        var repo = files.RuleRepository(Path.Combine(root, "priority.json"));
        var first = Rule(root);
        var second = Rule(root);
        second.Name = "İkinci";
        repo.Save([first, second]);
        using var control = new RulesControl(repo);
        using var host = new Form();
        host.Controls.Add(control);
        host.CreateControl();
        control.CreateControl();
        int changes = 0;
        control.RulesChanged += (_, _) => changes++;
        WaitForRulesLoad(control);
        var grid = Field<DataGridView>(control, "grid");
        grid.CurrentCell = grid.Rows[1].Cells[2];
        Check(Field<Button>(control, "moveUpButton").Enabled && !Field<Button>(control, "moveDownButton").Enabled, "Priority boundary buttons");
        Invoke(control, "MoveRule", -1);
        WaitForRulesIdle(control);
        Check(repo.Load().Select(r => r.Id).SequenceEqual([second.Id, first.Id]), "Priority move persisted in JSON array order");
        Check(changes == 2, "Load and reorder notify preview invalidation");
        Check(((OrganizationRule)grid.CurrentRow!.DataBoundItem!).Id == second.Id, "Moved rule remains selected");
        Invoke(control, "MoveRule", 1);
        WaitForRulesIdle(control);
        Check(files.RuleRepository(Path.Combine(root, "priority.json")).Load().Select(r => r.Id).SequenceEqual([first.Id, second.Id]), "Reverse priority move reloads correctly");
        Invoke(control, "MoveRule", 1);
        WaitForRulesIdle(control);
        Check(repo.Load().Count == 2, "Out-of-bounds move preserves rules");
        using var secondControl = new RulesControl(repo);
        WaitForRulesLoad(secondControl);
        Check(Field<List<OrganizationRule>>(secondControl, "rules").Select(r => r.Id).SequenceEqual([first.Id, second.Id]), "New rules control uses stored priority");

        var repeatedRepo = files.RuleRepository(Path.Combine(root, "priority-repeat.json"));
        var third = Rule(root);
        third.Name = "Üçüncü";
        repeatedRepo.Save([first, second, third]);
        using var repeatedControl = new RulesControl(repeatedRepo);
        using var repeatedHost = new Form();
        repeatedHost.Controls.Add(repeatedControl);
        repeatedHost.CreateControl();
        repeatedControl.CreateControl();
        WaitForRulesLoad(repeatedControl);
        var repeatedGrid = Field<DataGridView>(repeatedControl, "grid");
        var up = Field<Button>(repeatedControl, "moveUpButton");
        var down = Field<Button>(repeatedControl, "moveDownButton");
        repeatedGrid.CurrentCell = repeatedGrid.Rows[2].Cells[2];

        void CheckMovedSelection(int expectedIndex)
        {
            var current = repeatedGrid.CurrentRow;
            Check(current is not null && current.Index == expectedIndex
                && current.DataBoundItem is OrganizationRule selected && selected.Id == third.Id
                && repeatedGrid.Rows[expectedIndex].Selected, "Selection follows rule identity at its new priority");
        }

        Invoke(up, "OnClick", EventArgs.Empty);
        WaitForRulesIdle(repeatedControl);
        CheckMovedSelection(1);
        // Gecikmiş bağlama tamamlanmasının seçimi yeniden kurmasını ayrıca sınar.
        repeatedGrid.ClearSelection();
        repeatedGrid.CurrentCell = null;
        Invoke(repeatedGrid, "OnDataBindingComplete", new DataGridViewBindingCompleteEventArgs(System.ComponentModel.ListChangedType.Reset));
        CheckMovedSelection(1);
        Check(up.Enabled, "Repeated upward move needs no manual reselection");
        Invoke(up, "OnClick", EventArgs.Empty);
        WaitForRulesIdle(repeatedControl);
        CheckMovedSelection(0);
        Check(!up.Enabled && down.Enabled, "Top boundary disables only upward movement");
        Invoke(repeatedControl, "MoveRule", -1);
        WaitForRulesIdle(repeatedControl);
        CheckMovedSelection(0);
        Check(repeatedRepo.Load().Select(r => r.Id).SequenceEqual([third.Id, first.Id, second.Id]),
            "Repeated upward movement persists priority without changing boundary order");
        Invoke(down, "OnClick", EventArgs.Empty);
        WaitForRulesIdle(repeatedControl);
        CheckMovedSelection(1);
        Invoke(down, "OnClick", EventArgs.Empty);
        WaitForRulesIdle(repeatedControl);
        CheckMovedSelection(2);
        Check(!down.Enabled && up.Enabled, "Bottom boundary disables only downward movement");
        Invoke(repeatedControl, "MoveRule", 1);
        WaitForRulesIdle(repeatedControl);
        CheckMovedSelection(2);
        WaitForRulesLoad(repeatedControl);
        CheckMovedSelection(2);
        Check(repeatedRepo.Load().Select(r => r.Id).SequenceEqual([first.Id, second.Id, third.Id]),
            "Reload retains selection and stored priority after repeated downward movement");
    }

    private static void Capture(Form form, string path)
    {
#if TEST_VISUAL
        CaptureVisual(form, path);
#else
        PrepareLayout(form);
#endif
    }

    private static void PrepareLayout(Form form)
    {
        form.CreateControl();
        for (int pass = 0; pass < 3; pass++)
        {
            form.PerformLayout();
            foreach (var control in Descendants(form).ToList()) control.PerformLayout();
            Application.DoEvents();
        }
    }
}
