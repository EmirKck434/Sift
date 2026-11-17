using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Sift.Data;
using Sift.Forms;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// Ek NuGet paketi gerektirmeyen, başarısızlıkta sıfırdan farklı kod döndüren test çalıştırıcısı.
internal static class Program
{
    private static int passed;
    private static bool renderPreviews;

    [STAThread]
    private static int Main(string[] args)
    {
        renderPreviews = args.Contains("--visual", StringComparer.OrdinalIgnoreCase);
        var root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            ApplicationConfiguration.Initialize();
            TestMatching(root);
            TestJson(root);
            TestMultipleValues(root);
            TestLegacyJson(root);
            TestSorting();
            TestScanning(root);
            TestEditor(root);
            TestRulesControl(root);
            TestScanUi(root);
            TestSortingUi(root);
            TestEditorLayout(root);
            Console.WriteLine($"PASS: {passed} assertions. Fixtures: {root}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        passed++;
    }

    private static void Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { passed++; return; }
        throw new Exception(message);
    }

    private static OrganizationRule Rule(string root) => new()
    {
        Name = "PDF dekontları", TargetFolder = root, Extension = "pdf"
    };

    private static void TestMatching(string root)
    {
        var matcher = new RuleMatchingService();
        var file = new FileItem { Name = "Banka_DEKONT.PDF", Extension = ".PDF", SizeInBytes = 2048, LastModified = new DateTime(2026, 5, 10, 14, 30, 0) };
        var rule = Rule(root);
        Check(matcher.Matches(file, rule), "PDF without dot, ignore case");
        rule.Extension = " .pDf ";
        Check(matcher.Matches(file, rule), "PDF with dot and whitespace");
        rule.NameContains = "dekont";
        Check(matcher.Matches(file, rule), "AND name and extension");
        rule.NameContains = "fatura";
        Check(!matcher.Matches(file, rule), "AND must reject one failed condition");
        rule.Extension = null;
        rule.NameContains = "banka";
        Check(matcher.Matches(file, rule), "Name-only match");
        rule.NameContains = null;
        rule.SizeInBytes = 2047;
        Check(matcher.Matches(file, rule), "Greater than");
        rule.SizeInBytes = 2048;
        Check(!matcher.Matches(file, rule), "Size equal is not greater");
        rule.SizeComparison = SizeComparison.LessThan;
        Check(!matcher.Matches(file, rule), "Size equal is not less");
        rule.SizeInBytes = 2049;
        Check(matcher.Matches(file, rule), "Less than");
        rule.ModifiedDate = new DateTime(2026, 5, 11);
        Check(matcher.Matches(file, rule), "Before day");
        rule.ModifiedDate = new DateTime(2026, 5, 10);
        Check(!matcher.Matches(file, rule), "Same day not before");
        rule.DateComparison = DateComparison.After;
        Check(!matcher.Matches(file, rule), "Same day not after");
        rule.ModifiedDate = new DateTime(2026, 5, 9);
        Check(matcher.Matches(file, rule), "After day");
        rule.Extension = "pdf";
        rule.NameContains = "dekont";
        Check(matcher.Matches(file, rule), "All four conditions");
        rule.IsActive = false;
        Check(!matcher.Matches(file, rule), "Inactive rule");
        rule.IsActive = true;
        rule.Extension = "txt";
        Check(!matcher.Matches(file, rule), "Wrong extension");
        rule = Rule(root);
        rule.Extension = null;
        Check(RuleValidation.GetError(rule) is not null, "Empty conditions invalid");
        rule.Extension = ".";
        Check(RuleValidation.GetError(rule) is not null, "Empty extension invalid");
        rule.Extension = "../pdf";
        Check(RuleValidation.GetError(rule) is not null, "Invalid extension");
        rule.Extension = "pdf";
        rule.SizeInBytes = -1;
        Check(RuleValidation.GetError(rule) is not null, "Negative size");
    }

    private static void TestJson(string root)
    {
        var path = Path.Combine(root, "data", "rules.json");
        var repo = new JsonRuleRepository(path);
        Check(repo.Load().Count == 0, "Missing JSON");
        var rule = Rule(root);
        var invalid = Rule(root);
        invalid.Name = "";
        Throws<ArgumentException>(() => repo.Save([invalid]), "Invalid new rule rejected");
        Check(!File.Exists(path) && !Directory.Exists(Path.GetDirectoryName(path)), "Invalid input creates no JSON, temp file or directory");
        Throws<ArgumentException>(() => repo.Save([null!]), "Null rule rejected");
        Check(!File.Exists(path), "Null input creates no JSON");
        repo.Save([rule]);
        var previousJson = File.ReadAllText(path);
        Throws<ArgumentException>(() => repo.Save([invalid]), "Invalid update rejected");
        Check(File.ReadAllText(path) == previousJson, "Invalid update preserves exact previous JSON");
        Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any(), "Invalid update creates no temporary file");
        var loaded = new JsonRuleRepository(path).Load().Single();
        Check(loaded.Id == rule.Id && loaded.Extensions.SequenceEqual([".pdf"]), "Create and reload");
        loaded.Name = "Düzenlenen kural";
        loaded.IsActive = false;
        repo.Save([loaded]);
        Check(repo.Load().Single().Name == loaded.Name && !repo.Load().Single().IsActive, "Edit and deactivate");
        repo.Save([]);
        Check(repo.Load().Count == 0, "Delete and reload");
        File.WriteAllText(path, "{ broken");
        Throws<JsonException>(() => repo.Load(), "Broken JSON");
        Check(File.ReadAllText(path) == "{ broken", "Corrupt data preserved");
        File.WriteAllText(path, "null");
        Throws<JsonException>(() => repo.Load(), "Null JSON");
        File.WriteAllText(path, "[null]");
        Throws<JsonException>(() => repo.Load(), "Null entry");
        File.WriteAllText(path, "[{}]");
        Throws<JsonException>(() => repo.Load(), "Invalid entry");
        Throws<ArgumentException>(() => repo.Save([rule, rule]), "Duplicate IDs");
        repo.Save([rule]);
        Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any(), "No leftover temp file");
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            bool rejected = false;
            try { repo.Save([]); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { rejected = true; }
            Check(rejected, "Failed save reports file lock");
        }
        Check(repo.Load().Single().Id == rule.Id, "Failed save preserves previous JSON");
        Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any(), "Failed save removes temp file");
        var blocked = new JsonRuleRepository(root); // Dosya yerine klasör: erişim hatası yutulmamalı.
        Throws<UnauthorizedAccessException>(() => blocked.Load(), "Storage access failure");
    }

    private static void TestScanning(string root)
    {
        var folder = Path.Combine(root, "scan");
        Directory.CreateDirectory(folder);
        var service = new FileListingService();
        Check(service.Scan(folder, new()).Files.Count == 0, "Empty directory");
        var nested = Directory.CreateDirectory(Path.Combine(folder, "child")).FullName;
        File.WriteAllText(Path.Combine(nested, "child.pdf"), "nested");
        var visible = Path.Combine(folder, "visible.PDF");
        File.WriteAllBytes(visible, new byte[2048]);
        var hidden = Path.Combine(folder, "hidden.txt");
        File.WriteAllText(hidden, "hidden");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var system = Path.Combine(folder, "system.txt");
        File.WriteAllText(system, "system");
        File.SetAttributes(system, FileAttributes.System);
        var hiddenDirectory = Directory.CreateDirectory(Path.Combine(folder, "hidden-child"));
        File.WriteAllText(Path.Combine(hiddenDirectory.FullName, "secret.txt"), "hidden child");
        hiddenDirectory.Attributes |= FileAttributes.Hidden;
        var direct = service.Scan(folder, new());
        Check(direct.Files.Count == 1, "Default hidden/system exclusion and no recursion");
        var item = direct.Files.Single();
        Check(item.SizeInBytes == 2048 && item.Extension == ".PDF" && item.Location == folder && item.LastModified != default, "Metadata and location");
        Check(service.Scan(folder, new(true)).Files.Count == 3, "Show hidden/system");
        Check(service.Scan(folder, new(false, true)).Files.Count == 2, "Recursive with hidden folder exclusion");
        Check(service.Scan(folder, new(true, true)).Files.Count == 5, "Recursive with all hidden");
        Check(File.ReadAllBytes(visible).Length == 2048, "Read-only scan");
        Throws<DirectoryNotFoundException>(() => service.Scan(Path.Combine(folder, "missing"), new()), "Missing root");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Throws<OperationCanceledException>(() => service.Scan(folder, new(), cancellation.Token), "Cancelled scan");

        // Yalnızca bu testin oluşturduğu klasörün ACL'si değiştirilir ve finally'de geri alınır.
        var restricted = Directory.CreateDirectory(Path.Combine(folder, "restricted"));
        File.WriteAllText(Path.Combine(restricted.FullName, "blocked.txt"), "blocked");
        var deniedAcl = restricted.GetAccessControl();
        var denyRule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        deniedAcl.AddAccessRule(denyRule);
        try
        {
            restricted.SetAccessControl(deniedAcl);
            Throws<UnauthorizedAccessException>(() => service.Scan(restricted.FullName, new()), "Denied root");
            var result = service.Scan(folder, new(false, true));
            Check(result.SkippedItems == 1 && result.Files.Count == 2, "Denied child skipped, other results retained");
        }
        finally
        {
            deniedAcl.RemoveAccessRuleSpecific(denyRule);
            restricted.SetAccessControl(deniedAcl);
        }
    }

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
        Check(editor.SavedRule is { IsActive: true } && editor.SavedRule.Extensions.SequenceEqual([".pdf"]), "Editor creates rule");
        var original = editor.SavedRule!;
        original.SizeInBytes = 1025;
        using var edit = new RuleEditorForm(original);
        Field<TextBox>(edit, "nameBox").Text = "Yeni ad";
        Field<CheckBox>(edit, "activeBox").Checked = false;
        Invoke(edit, "Save_Click", null, EventArgs.Empty);
        Check(edit.SavedRule?.Id == original.Id && edit.SavedRule.Name == "Yeni ad" && !edit.SavedRule.IsActive, "Editor updates same identity");
        Check(edit.SavedRule?.SizeInBytes == 1025, "Unedited byte threshold preserved");
        Check(original.Name == "Test kuralı" && original.IsActive, "Editor does not mutate original");
        var help = Field<ToolTip>(editor, "helpToolTip");
        var icons = Descendants(editor).OfType<Label>().Where(c => c.Text == "?").ToList();
        Check(icons.Count == 6 && icons.All(icon => !string.IsNullOrEmpty(help.GetToolTip(icon))), "Six help icons have tooltips");
        Check(icons.Any(icon => help.GetToolTip(icon)?.Contains("kaynak klasör değildir") == true), "Target help distinguishes destination from source");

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
        Check(pending.SavedRule!.Keywords.SequenceEqual(["ders"]), "Save commits pending keyword");
    }

    private static void TestRulesControl(string root)
    {
        var repo = new JsonRuleRepository(Path.Combine(root, "ui-rules.json"));
        var multiple = Rule(root);
        multiple.Keywords = ["lecture", "ders"];
        multiple.Extensions = [".pptx"];
        repo.Save([multiple]);
        using var control = new RulesControl(repo);
        using var host = new Form();
        host.Controls.Add(control);
        host.CreateControl();
        control.CreateControl();
        Invoke(control, "LoadRules");
        var grid = Field<DataGridView>(control, "grid");
        Check(grid.Rows.Count == 1, "Rules grid loads JSON");
        grid.CurrentCell = grid.Rows[0].Cells[1];
        Invoke(control, "ToggleRule");
        Check(!repo.Load().Single().IsActive, "Toggle persists");
        Check(repo.Load().Single().Keywords.SequenceEqual(["lecture", "ders"])
            && repo.Load().Single().Extensions.SequenceEqual([".pptx", ".pdf"]), "Toggle preserves all keyword and extension values");
        Invoke(control, "SaveRules", new List<OrganizationRule>());
        Check(repo.Load().Count == 0 && grid.Rows.Count == 0, "Delete persistence refreshes UI");
    }

    private static void TestScanUi(string root)
    {
        using var form = new MainForm(new JsonRuleRepository(Path.Combine(root, "scan-ui-rules.json")));
        form.CreateControl();
        var pathBox = Field<TextBox>(form, "folderPathTextBox");
        var grid = Field<DataGridView>(form, "filesGrid");
        var hidden = Field<CheckBox>(form, "showHiddenCheckBox");
        var recursive = Field<CheckBox>(form, "includeSubfoldersCheckBox");
        Check(!hidden.Checked && !recursive.Checked, "Scan options default off");
        pathBox.Text = Path.Combine(root, "scan");
        var older = (Task)Invoke(form, "RefreshFilesAsync")!;
        var newestFolder = Directory.CreateDirectory(Path.Combine(root, "newest")).FullName;
        File.WriteAllText(Path.Combine(newestFolder, "newest.txt"), "newest");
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
        Check(((List<FileItem>)grid.DataSource!).Count == 6, $"Recursive option automatically refreshes: actual {((List<FileItem>)grid.DataSource!).Count}");
        Check(Field<Label>(form, "statusLabel").Text.Contains("6"), "Total count shown");
        form.Size = new Size(800, 550);
        Check(form.Controls[0].Dock == DockStyle.Fill, "Tabs fill resized window");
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

    private static void TestMultipleValues(string root)
    {
        var rule = new OrganizationRule
        {
            Name = "Dersler", TargetFolder = root,
            Keywords = ["lecture", "ders"], Extensions = [".pdf", "pptx"]
        };
        var matcher = new RuleMatchingService();
        FileItem File(string name, string extension) => new() { Name = name, Extension = extension };
        Check(matcher.Matches(File("LECTURE.PDF", ".PDF"), rule), "First keyword and first extension");
        Check(matcher.Matches(File("ders.pptx", ".pptx"), rule), "Second keyword and second extension");
        Check(matcher.Matches(File("ders.pdf", ".pdf"), rule), "OR within groups");
        Check(!matcher.Matches(File("notes.pdf", ".pdf"), rule), "AND requires name group");
        Check(!matcher.Matches(File("lecture.txt", ".txt"), rule), "AND requires extension group");
        rule.IsActive = false;
        Check(!matcher.Matches(File("ders.pdf", ".pdf"), rule), "Multi-value inactive rule");
        rule.IsActive = true;
        var repo = new JsonRuleRepository(Path.Combine(root, "multiple.json"));
        repo.Save([rule]);
        var reloaded = repo.Load().Single();
        Check(reloaded.Keywords.SequenceEqual(rule.Keywords) && reloaded.Extensions.SequenceEqual([".pdf", ".pptx"]), "Multi-value JSON roundtrip");
        Check(matcher.Matches(File("ders.PPTX", ".PPTX"), reloaded), "Reloaded OR matching");
        reloaded.Keywords = [" "];
        Check(RuleValidation.GetError(reloaded) is not null, "Blank keyword list item rejected");
        reloaded.Keywords = [];
        reloaded.Extensions = [""];
        Check(RuleValidation.GetError(reloaded) is not null, "Blank extension list item rejected");
    }

    private static void TestLegacyJson(string root)
    {
        var path = Path.Combine(root, "legacy.json");
        var id = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new[] { new
        {
            Id = id, Name = "Eski kural", TargetFolder = root, IsActive = false,
            NameContains = "dekont", Extension = "PDF", SizeInBytes = 1025,
            SizeComparison = 0, ModifiedDate = new DateTime(2026, 1, 1), DateComparison = 1
        } });
        File.WriteAllText(path, json);
        var repo = new JsonRuleRepository(path);
        var loaded = repo.Load().Single();
        Check(loaded.Id == id && !loaded.IsActive && loaded.SizeInBytes == 1025 && loaded.ModifiedDate == new DateTime(2026, 1, 1), "Legacy metadata preserved");
        Check(loaded.Keywords.SequenceEqual(["dekont"]) && loaded.Extensions.SequenceEqual([".pdf"]), "Legacy fields migrated to lists");
        Check(File.ReadAllText(path) == json, "Loading legacy JSON does not rewrite file");
        using var editor = new RuleEditorForm(loaded);
        Field<RuleValueListControl>(editor, "keywordsControl").TryAdd("lecture", out _);
        Field<RuleValueListControl>(editor, "extensionsControl").TryAdd("pptx", out _);
        Invoke(editor, "Save_Click", null, EventArgs.Empty);
        repo.Save([editor.SavedRule!]);
        loaded = repo.Load().Single();
        Check(loaded.Id == id && loaded.Keywords.Count == 2 && loaded.Extensions.Count == 2, "Edit legacy rule and reload preserves all values");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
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
        repo.Save([removalEditor.SavedRule!]);
        Check(repo.Load().Single().Keywords.SequenceEqual(["lecture"]), "Removing one keyword persists and retains other keywords");
    }

    private static List<FileItem> SortItems() =>
    [
        new() { Name = "c.pdf", Extension = ".pdf", SizeInBytes = 2048, LastModified = new DateTime(2026, 2, 1), FullPath = @"C:\z\c.pdf" },
        new() { Name = "a.txt", Extension = ".txt", SizeInBytes = 10240, LastModified = new DateTime(2025, 12, 31), FullPath = @"C:\a\a.txt" },
        new() { Name = "b.docx", Extension = ".docx", SizeInBytes = 1048576, LastModified = new DateTime(2026, 1, 2), FullPath = @"C:\m\b.docx" }
    ];

    private static void TestSorting()
    {
        var sorter = new FileSortingService();
        var files = SortItems();
        foreach (var column in Enum.GetValues<FileSortColumn>())
        {
            var ascending = sorter.Sort(files, column, false);
            var descending = sorter.Sort(files, column, true);
            Check(ascending.Select(f => f.Name).SequenceEqual(descending.AsEnumerable().Reverse().Select(f => f.Name)), column + " bidirectional sorting");
        }
        Check(sorter.Sort(files, FileSortColumn.Size, false).Select(f => f.SizeInBytes).SequenceEqual([2048L, 10240L, 1048576L]), "Numeric size sort across KB/MB");
        Check(sorter.Sort(files, FileSortColumn.LastModified, false).Select(f => f.Name).SequenceEqual(["a.txt", "b.docx", "c.pdf"]), "Chronological date sort");
        Check(sorter.Sort([], FileSortColumn.Size, false).Count == 0, "Empty sorting");
        Check(files[0].Name == "c.pdf", "Sorting does not mutate original list");
    }

    private static void TestSortingUi(string root)
    {
        using var form = new MainForm(new JsonRuleRepository(Path.Combine(root, "sort-ui-rules.json")));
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
        var folder = Directory.CreateDirectory(Path.Combine(root, "sort-refresh")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "small.pdf"), new byte[10]);
        File.WriteAllBytes(Path.Combine(folder, "large.pdf"), new byte[2000]);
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

    private static void Capture(Form form, string path)
    {
        if (renderPreviews && !form.Visible)
        {
            // Gerçek yerleşimi çizmek için pencere oluşturulur; ekranda görünmez.
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            form.Show();
        }
        form.CreateControl();
        for (int pass = 0; pass < 3; pass++)
        {
            form.PerformLayout();
            foreach (var control in Descendants(form).ToList()) control.PerformLayout();
            Application.DoEvents();
        }
        if (renderPreviews)
        {
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            bitmap.Save(path);
        }
    }
}
