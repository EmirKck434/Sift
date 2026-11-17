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
    private bool loaded;

    public RulesControl() : this(new JsonRuleRepository()) { }

    public RulesControl(IRuleRepository repository)
    {
        this.repository = repository;
        Font = new Font("Segoe UI", 10F);
        BackColor = Color.FromArgb(245, 247, 250);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        layout.Controls.Add(new Label { Text = "Kurallar • Aktif koşullar AND mantığıyla değerlendirilir", Dock = DockStyle.Fill }, 0, 0);
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill };
        addButton = new Button { Text = "Yeni kural", AutoSize = true };
        editButton = new Button { Text = "Düzenle", AutoSize = true };
        deleteButton = new Button { Text = "Sil", AutoSize = true };
        toggleButton = new Button { Text = "Aktif / Pasif", AutoSize = true };
        var reload = new Button { Text = "Yeniden yükle", AutoSize = true };
        toolbar.Controls.AddRange([addButton, editButton, deleteButton, toggleButton, reload]);
        layout.Controls.Add(toolbar, 0, 1);
        grid = new DataGridView
        {
            Dock = DockStyle.Fill, AutoGenerateColumns = false, ReadOnly = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BackgroundColor = Color.White, BorderStyle = BorderStyle.None
        };
        grid.Columns.Add(new DataGridViewCheckBoxColumn { DataPropertyName = nameof(OrganizationRule.IsActive), HeaderText = "Aktif", FillWeight = 15 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(OrganizationRule.Name), HeaderText = "Kural adı", FillWeight = 35 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(OrganizationRule.TargetFolder), HeaderText = "Hedef klasör", FillWeight = 50 });
        foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        grid.SelectionChanged += (_, _) => UpdateButtons();
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) EditRule(); };
        layout.Controls.Add(grid, 0, 2);
        status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
        layout.Controls.Add(status, 0, 3);
        Controls.Add(layout);
        addButton.Click += (_, _) => EditRule(true);
        editButton.Click += (_, _) => EditRule();
        deleteButton.Click += (_, _) => DeleteRule();
        toggleButton.Click += (_, _) => ToggleRule();
        reload.Click += (_, _) => LoadRules();
        Load += (_, _) => LoadRules();
        UpdateButtons();
    }

    private OrganizationRule? SelectedRule => grid.CurrentRow?.DataBoundItem as OrganizationRule;

    private void UpdateButtons()
    {
        addButton.Enabled = loaded;
        editButton.Enabled = deleteButton.Enabled = toggleButton.Enabled = loaded && SelectedRule is not null;
    }

    private void LoadRules()
    {
        try
        {
            rules = repository.Load();
            loaded = true;
            RefreshGrid();
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            loaded = false;
            status.Text = "Kurallar okunamadı. Dosyayı düzeltip Yeniden yükle'yi kullanın. Mevcut kayıt korunur.";
            ShowStorageError(ex);
        }
        UpdateButtons();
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
        try
        {
            repository.Save(next);
            rules = next;
            RefreshGrid();
        }
        catch (Exception ex) when (IsStorageError(ex)) { ShowStorageError(ex); }
    }

    private void RefreshGrid()
    {
        grid.DataSource = null;
        grid.DataSource = rules;
        grid.ClearSelection();
        grid.CurrentCell = null;
        status.Text = $"{rules.Count} kural • Değişiklikler JSON'a kaydedilir. Dosya taşıma yapılmaz.";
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
