using System.Security;
using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Forms;

public sealed class RulesControl : UserControl
{
    private readonly IRuleRepository repository;
    private List<OrganizationRule> rules = [];
    private readonly DataGridView grid;
    private readonly Label status;
    private readonly Button addButton;
    private readonly Button editButton;
    private readonly Button deleteButton;
    private readonly Button toggleButton;
    private readonly Button moveUpButton;
    private readonly Button moveDownButton;
    private bool loaded;
    private Guid? selectionToRestore;
    public event EventHandler? RulesChanged;

    public RulesControl() : this(new JsonRuleRepository()) { }

    public RulesControl(IRuleRepository repository)
    {
        this.repository = repository;
        Font = new Font("Segoe UI", 10F);
        BackColor = EspressoTheme.Background;
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 2 };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.Controls.Add(EspressoLayout.Header("Kurallar", "Dosyaların için koşullar oluştur, önceliklerini düzenle."), 0, 0);
        var card = new EspressoCard { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "Kurallar • En üstteki aktif kural en yüksek önceliğe sahiptir", Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 16) }, 0, 0);
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(0, 0, 0, 10) };
        addButton = new EspressoButton { Text = "Yeni kural", AutoSize = true };
        editButton = new EspressoButton { Text = "Düzenle", AutoSize = true };
        deleteButton = new EspressoButton { Text = "Sil", AutoSize = true };
        toggleButton = new EspressoButton { Text = "Aktif / Pasif", AutoSize = true };
        moveUpButton = new EspressoButton { Text = "Yukarı ▲", AutoSize = true };
        moveDownButton = new EspressoButton { Text = "Aşağı ▼", AutoSize = true };
        var reload = new EspressoButton { Text = "Yeniden yükle", AutoSize = true };
        toolbar.Controls.AddRange([addButton, editButton, deleteButton, toggleButton, moveUpButton, moveDownButton, reload]);
        layout.Controls.Add(toolbar, 0, 1);
        grid = new DataGridView
        {
            Dock = DockStyle.Fill, AutoGenerateColumns = false, ReadOnly = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BorderStyle = BorderStyle.None
        };
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Öncelik", FillWeight = 12, Name = "Priority", ReadOnly = true });
        grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex == 0 && e.RowIndex >= 0) e.Value = e.RowIndex + 1;
        };
        grid.Columns.Add(new DataGridViewCheckBoxColumn { DataPropertyName = nameof(OrganizationRule.IsActive), HeaderText = "Aktif", FillWeight = 15 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(OrganizationRule.Name), HeaderText = "Kural adı", FillWeight = 35 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(OrganizationRule.TargetFolder), HeaderText = "Hedef klasör", FillWeight = 50 });
        foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        grid.SelectionChanged += (_, _) => UpdateButtons();
        grid.DataBindingComplete += (_, _) => RestoreSelection();
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) EditRule(); };
        layout.Controls.Add(grid, 0, 2);
        status = new Label { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        layout.Controls.Add(status, 0, 3);
        card.Controls.Add(layout);
        shell.Controls.Add(card, 0, 1);
        Controls.Add(shell);
        addButton.Click += (_, _) => EditRule(true);
        editButton.Click += (_, _) => EditRule();
        deleteButton.Click += (_, _) => DeleteRule();
        toggleButton.Click += (_, _) => ToggleRule();
        moveUpButton.Click += (_, _) => MoveRule(-1);
        moveDownButton.Click += (_, _) => MoveRule(1);
        reload.Click += (_, _) => LoadRules();
        Load += (_, _) => LoadRules();
        UpdateButtons();
        EspressoTheme.Apply(this);
        EspressoTheme.StyleButton(addButton, primary: true);
        status.ForeColor = EspressoTheme.Muted;
    }

    private OrganizationRule? SelectedRule => grid.CurrentRow?.DataBoundItem as OrganizationRule;

    private void UpdateButtons()
    {
        addButton.Enabled = loaded;
        editButton.Enabled = deleteButton.Enabled = toggleButton.Enabled = loaded && SelectedRule is not null;
        int index = SelectedRule is { } selected ? rules.FindIndex(r => r.Id == selected.Id) : -1;
        moveUpButton.Enabled = loaded && index > 0;
        moveDownButton.Enabled = loaded && index >= 0 && index < rules.Count - 1;
    }

    private void LoadRules()
    {
        Guid? selectedId = SelectedRule?.Id;
        try
        {
            rules = repository.Load();
            loaded = true;
            RefreshGrid(selectedId);
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            loaded = false;
            status.Text = "Kurallar okunamadı. Dosyayı düzeltip Yeniden yükle'yi kullanın. Mevcut kayıt korunur.";
            ShowStorageError(ex);
        }
        UpdateButtons();
        RulesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EditRule(bool create = false)
    {
        if (!loaded || (!create && SelectedRule is null)) return;
        using var editor = new RuleEditorForm(create ? null : SelectedRule);
        if (editor.ShowDialog(this) != DialogResult.OK || editor.SavedRule is not { } edited) return;
        var next = rules.ToList();
        int index = next.FindIndex(r => r.Id == edited.Id);
        if (index < 0) next.Add(edited); else next[index] = edited;
        SaveRules(next);
    }

    private void DeleteRule()
    {
        if (!loaded || SelectedRule is not { } selected) return;
        if (MessageBox.Show(this, $"'{selected.Name}' kuralı silinsin mi?", "Kuralı sil",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        SaveRules(rules.Where(r => r.Id != selected.Id).ToList());
    }

    private void ToggleRule()
    {
        if (!loaded || SelectedRule is not { } selected) return;
        // Başarısız kayıtta ekrandaki kayıt değişmesin diye yeni bir nesne kullanılır.
        var updated = RuleValues.Normalize(selected);
        updated.IsActive = !selected.IsActive;
        SaveRules(rules.Select(r => r.Id == updated.Id ? updated : r).ToList());
    }

    private void SaveRules(List<OrganizationRule> next)
    {
        Guid? selectedId = SelectedRule?.Id;
        try
        {
            repository.Save(next);
            rules = next;
            RefreshGrid(selectedId);
            RulesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (IsStorageError(ex)) { ShowStorageError(ex); }
    }

    private void MoveRule(int offset)
    {
        if (!loaded || SelectedRule is not { } selected) return;
        int index = rules.FindIndex(r => r.Id == selected.Id);
        int destination = index + offset;
        if (index < 0 || destination < 0 || destination >= rules.Count) return;
        var next = rules.ToList();
        (next[index], next[destination]) = (next[destination], next[index]);
        SaveRules(next);
    }

    private void RefreshGrid(Guid? selectedId)
    {
        selectionToRestore = selectedId;
        grid.DataSource = null;
        grid.DataSource = rules;
        // Bağlama hemen veya daha sonra tamamlanabilir; seçim her iki durumda kimlikle kurulur.
        RestoreSelection();
        status.Text = $"{rules.Count} kural • JSON'a kaydedilir. Taşıma Önizleme sekmesinden onayla başlatılır.";
        UpdateButtons();
    }

    private void RestoreSelection()
    {
        grid.ClearSelection();
        grid.CurrentCell = null;
        if (selectionToRestore is Guid id)
        {
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.DataBoundItem is not OrganizationRule rule || rule.Id != id) continue;
                grid.CurrentCell = row.Cells[2];
                row.Selected = true;
                if (grid.IsHandleCreated && grid.Visible && row.Visible && !row.Displayed)
                    grid.FirstDisplayedScrollingRowIndex = row.Index;
                break;
            }
        }
        UpdateButtons();
    }

    private static bool IsStorageError(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException or JsonException;

    private void ShowStorageError(Exception ex)
    {
        string message = ex is JsonException
            ? "Kural JSON dosyası bozuk veya geçersiz. Dosya değiştirilmedi. Dosyayı düzeltip yeniden yükleyin."
            : "Kural dosyası okunamadı veya kaydedilemedi. Klasör izinlerini ve disk erişimini kontrol edin.";
        MessageBox.Show(this, message, "Kural verisi hatası", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
