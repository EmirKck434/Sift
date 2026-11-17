using Sift.Forms;
using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static void TestPreviewUi(string root)
    {
        var source = files.CreateDirectory(Path.Combine(root, "preview-ui-source")).FullName;
        files.WriteAllText(Path.Combine(source, "a.pdf"), "a");
        files.WriteAllText(Path.Combine(source, "b.txt"), "b");
        var repo = files.RuleRepository(Path.Combine(root, "preview-ui-rules.json"));
        var rule = Rule(Path.Combine(root, "preview-ui-target"));
        repo.Save([rule]);
        using var form = new MainForm(repo);
        form.CreateControl();
        var preview = Field<PreviewControl>(form, "previewControl");
        var grid = Field<DataGridView>(preview, "grid");
        var noSource = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        noSource.GetAwaiter().GetResult();
        Check(Field<Label>(preview, "stateLabel").Text.Contains("kaynak klasör seçin"), "Preview UI explains missing source");
        Field<TextBox>(form, "folderPathTextBox").Text = source;
        var generation = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        PumpUntil(() => generation.IsCompleted);
        generation.GetAwaiter().GetResult();
        Check(!preview.IsStale && ((List<PreviewItem>)grid.DataSource!).Count == 2, "Preview UI creates fresh result");
        Check(Field<Label>(preview, "summaryLabel").Text.Contains("Eşleşen: 1"), "Preview UI summary counts");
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
        using var concurrent = new PreviewControl(blocking);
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

        var tabs = (TabControl)form.Controls[0];
        Check(tabs.TabPages.Cast<TabPage>().Any(p => p.Text == "Önizleme"), "Main window includes preview tab");
        Field<TextBox>(form, "folderPathTextBox").Text = source;
        generation = (Task)Invoke(preview, "GeneratePreviewAsync")!;
        PumpUntil(() => generation.IsCompleted);
        tabs.SelectedIndex = 2;
        Capture(form, Path.Combine(root, "preview.png"));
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
