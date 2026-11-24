using System.Security;
using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Forms;

public sealed class RulesControl : UserControl
{
    private readonly IRuleRepository repository;
    private readonly RulesLoadOperation loadOperation;
    private readonly System.Windows.Forms.Timer loadStatusTimer = new() { Interval = 100 };
    private bool rulesNotificationAttempted, stateNotificationAttempted;
    private bool notificationFailure, notificationFailedThisOperation, notificationSafetyAttempted;
    private int notificationDepth;
    private readonly List<string> notificationErrors = [];
    private readonly Func<bool>? confirmReloadDiscard;
    private readonly Func<OrganizationRule?, RuleEditorForm> createEditor;
    private List<OrganizationRule> rules = [];
    private readonly DataGridView grid;
    private readonly Label status;
    private readonly Button addButton;
    private readonly Button editButton;
    private readonly Button deleteButton;
    private readonly Button toggleButton;
    private readonly Button moveUpButton;
    private readonly Button moveDownButton;
    private readonly Button reload;
    private bool ruleDialogActive;
    private bool loaded;
    private bool hasUnsavedChanges;
    public bool HasUnsavedChanges => hasUnsavedChanges;
    public bool IsLoading => loadOperation.IsLoading;
    public bool IsSaving => IsLoading && loadOperation.IsSaveOperation;
    public bool HasActiveDialog => ruleDialogActive;
    public bool CanUseSavedRules => !IsSaving && !notificationFailure && !loadOperation.RequiresReload && !hasUnsavedChanges;
    public bool HasNotificationFailure => notificationFailure;
    public string NotificationError => string.Join("; ", notificationErrors);
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Action<bool>? SetNotificationSafetyBlock { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<bool> CanBeginSave { get; set; } = () => true;
    private List<OrganizationRule>? pendingSaveDraft;
    private Guid? selectionToRestore;
    public event EventHandler? RulesChanged;
    public event EventHandler? RepositoryStateChanged;

    public RulesControl() : this(new JsonRuleRepository()) { }

    public RulesControl(IRuleRepository repository, Func<bool>? confirmReloadDiscard = null,
        Func<OrganizationRule?, RuleEditorForm>? createEditor = null)
    {
        this.createEditor = createEditor ?? (rule => new RuleEditorForm(rule));
        this.confirmReloadDiscard = confirmReloadDiscard;
        this.repository = repository is JsonRuleRepository json ? json.CreateEditingSession() : repository;
        loadOperation = new(this.repository);
        loadStatusTimer.Tick += (_, _) => SynchronizeLoadStatus();
        Font = new Font("Segoe UI", 10F);
        BackColor = EspressoTheme.Background;
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 2 };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.Controls.Add(EspressoLayout.Header(UiText.Rules, "Create rules for your files and set their priority."), 0, 0);
        var card = new EspressoCard { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "Rules • The first active rule has the highest priority", Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 16) }, 0, 0);
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(0, 0, 0, 10) };
        addButton = new EspressoButton { Text = UiText.NewRule, AutoSize = true };
        editButton = new EspressoButton { Text = "Edit", AutoSize = true };
        deleteButton = new EspressoButton { Text = "Delete", AutoSize = true };
        toggleButton = new EspressoButton { Text = "Enable / Disable", AutoSize = true };
        moveUpButton = new EspressoButton { Text = "Up ▲", AutoSize = true };
        moveDownButton = new EspressoButton { Text = "Down ▼", AutoSize = true };
        reload = new EspressoButton { Text = UiText.Reload, AutoSize = true };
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
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Priority", FillWeight = 12, Name = "Priority", ReadOnly = true });
        grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex == 0 && e.RowIndex >= 0) e.Value = e.RowIndex + 1;
        };
        grid.Columns.Add(new DataGridViewCheckBoxColumn { DataPropertyName = nameof(OrganizationRule.IsActive), HeaderText = UiText.Active, FillWeight = 15 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(OrganizationRule.Name), HeaderText = UiText.RuleName, FillWeight = 35 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(OrganizationRule.TargetFolder), HeaderText = UiText.DestinationFolder, FillWeight = 50 });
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
        reload.Click += async (_, _) => await LoadRules();
        Load += async (_, _) => await LoadRules();
        UpdateButtons();
        EspressoTheme.Apply(this);
        EspressoTheme.StyleButton(addButton, primary: true);
        status.ForeColor = EspressoTheme.Muted;
    }

    private OrganizationRule? SelectedRule => grid.CurrentRow?.DataBoundItem as OrganizationRule;
    private bool CanUseUi => !IsDisposed && !Disposing && !loadOperation.IsShuttingDown;
    private bool CanAcceptCommands => CanUseUi && !notificationFailure && notificationDepth == 0 && loadOperation.AcceptsCommands && !ruleDialogActive;
    private bool CanReload => CanUseUi && notificationDepth == 0 && loadOperation.CanLoad && !ruleDialogActive;

    public void SuspendCommandsForExit() { loadOperation.SuspendForExit(); if (CanUseUi) UpdateButtons(); }
    public void ResumeAfterCancelledExit() { loadOperation.ResumeAfterCancelledExit(); if (CanUseUi) UpdateButtons(); }
    public Task WaitForIdleAsync() => loadOperation.WaitForIdleAsync();
    public void RequestShutdown() => loadOperation.RequestShutdown();

    // UI timer/Exit call this on the owner thread; the worker never touches controls.
    public void SynchronizeLoadStatus()
    {
        if (!CanUseUi || notificationDepth > 0) return;
        if (loadOperation.State == RulesLoadState.UiUpdateFailed && !IsLoading)
        {
            loaded = false;
            if (loadOperation.IsSaveOperation && pendingSaveDraft is not null)
            {
                rules = pendingSaveDraft;
                hasUnsavedChanges = true;
            }
            status.Text = loadOperation.IsSaveOperation
                ? "The save result could not be safely displayed. The file may already have been saved. Editing is disabled. Changes remain in this window. Reload to reconcile the file; do not repeat the save."
                : "Rules could not be safely displayed. Editing is disabled. Reload to reconcile the file. Unsaved changes remain in this window; you can still exit Sift.";
            status.ForeColor = EspressoTheme.Error;
            UpdateButtons();
            PublishRulesChanged();
            if (!CanUseUi) return;
        }
        if (!IsLoading)
        {
            loadStatusTimer.Stop();
            if (loadOperation.State == RulesLoadState.Completed && !loadOperation.IsSaveOperation
                && !notificationFailedThisOperation && notificationFailure)
            {
                // Only an explicitly loaded/applied list with successful safety notifications recovers.
                notificationSafetyAttempted = false;
                try
                {
                    SetNotificationSafetyBlock?.Invoke(false);
                    notificationFailure = false;
                    notificationErrors.Clear();
                }
                catch (Exception ex) { RecordNotificationFailure("Safety recovery", ex); }
            }
            if (!stateNotificationAttempted)
            {
                stateNotificationAttempted = true;
                Publish(RepositoryStateChanged, "RepositoryStateChanged");
            }
            if (!CanUseUi) return;
            if (notificationFailure)
            {
                loadOperation.RequireReload();
                loaded = false;
                if (loadOperation.IsSaveOperation && pendingSaveDraft is not null)
                { rules = pendingSaveDraft; hasUnsavedChanges = true; }
                status.Text = "Rule notifications could not be fully delivered. The file may already have been saved. "
                    + "Editing and new file operations are blocked. Changes remain in this window; Reload to reconcile. " + NotificationError;
                status.ForeColor = EspressoTheme.Error;
            }
            else if (loadOperation.State == RulesLoadState.Completed) pendingSaveDraft = null;
            UpdateButtons();
        }
    }

    private void BeginNotifications()
    {
        rulesNotificationAttempted = stateNotificationAttempted = false;
        notificationFailedThisOperation = false;
    }

    private void PublishRulesChanged()
    {
        if (rulesNotificationAttempted || !CanUseUi) return;
        rulesNotificationAttempted = true; // An attempted publication is not a successful delivery.
        Publish(RulesChanged, "RulesChanged");
    }

    private void Publish(EventHandler? handlers, string name)
    {
        notificationDepth++;
        try
        {
            foreach (EventHandler handler in handlers?.GetInvocationList() ?? [])
            {
                if (!CanUseUi) break;
                try { handler(this, EventArgs.Empty); }
                catch (Exception ex) { RecordNotificationFailure(name, ex); }
            }
        }
        finally { notificationDepth--; }
    }

    private void RecordNotificationFailure(string name, Exception error)
    {
        notificationFailure = notificationFailedThisOperation = true;
        loadOperation.RequireReload();
        loaded = false;
        // A later observer can open a nested message loop/Exit before Publish returns.
        // Publish the safety-relevant draft/dirty state immediately, not on the next timer tick.
        if (loadOperation.IsSaveOperation && pendingSaveDraft is not null)
        { rules = pendingSaveDraft; hasUnsavedChanges = true; }
        if (notificationErrors.Count < 8) notificationErrors.Add(name + ": " + error.Message);
        if (!notificationSafetyAttempted)
        {
            notificationSafetyAttempted = true;
            // Independent fail-closed latch; do not retry observers or the disk operation.
            try { SetNotificationSafetyBlock?.Invoke(true); }
            catch (Exception ex)
            { if (notificationErrors.Count < 8) notificationErrors.Add("Safety stop: " + ex.Message); }
        }
    }

    private void UpdateButtons()
    {
        if (!CanUseUi) return;
        grid.Enabled = CanAcceptCommands && loaded;
        reload.Enabled = CanReload;
        addButton.Enabled = CanAcceptCommands && loaded;
        editButton.Enabled = deleteButton.Enabled = toggleButton.Enabled = CanAcceptCommands && loaded && SelectedRule is not null;
        int index = SelectedRule is { } selected ? rules.FindIndex(r => r.Id == selected.Id) : -1;
        moveUpButton.Enabled = CanAcceptCommands && loaded && index > 0;
        moveDownButton.Enabled = CanAcceptCommands && loaded && index >= 0 && index < rules.Count - 1;
    }

    private Task LoadRules()
    {
        if (!CanReload) return loadOperation.WaitForIdleAsync();
        Guid? selectedId = SelectedRule?.Id;
        bool attempted = false;
        var loading = loadOperation.StartAsync(
            () => !hasUnsavedChanges || (confirmReloadDiscard?.Invoke() ?? (AppDialog.Show(this,
            "Reload rules from disk and discard the unsaved changes shown here? Choose No to keep them in this window.",
            "Reload Rules", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes)),
            () =>
            {
                attempted = true;
                BeginNotifications();
                loadStatusTimer.Start();
                UpdateButtons();
                status.Text = "Loading rules… Please wait.";
                status.ForeColor = EspressoTheme.Muted;
            },
            loadedRules =>
            {
                if (!CanUseUi) return;
                var previousRules = rules;
                bool previousUnsaved = hasUnsavedChanges;
                try
                {
                    rules = loadedRules;
                    loaded = true;
                    RefreshGrid(selectedId);
                    status.ForeColor = EspressoTheme.Muted;
                    hasUnsavedChanges = false;
                    pendingSaveDraft = null;
                }
                catch
                {
                    // Binding can fail after repository.Load advanced its expected disk version.
                    // Preserve the draft; the operation's UI-failure barrier blocks all writes.
                    rules = previousRules;
                    hasUnsavedChanges = previousUnsaved;
                    loaded = false;
                    throw;
                }
            },
            ex =>
            {
                if (!CanUseUi) return;
                loaded = false;
                status.Text = hasUnsavedChanges
                    ? "Reload failed. Unsaved changes remain in this window. Rules are read-only; correct the file and try Reload again."
                    : "Unable to load rules. Correct the file and select Reload. Existing data is preserved.";
                status.ForeColor = EspressoTheme.Error;
                ShowStorageError(ex);
            },
            () =>
            {
                if (!CanUseUi) return;
                UpdateButtons();
                if (attempted) PublishRulesChanged();
            });
        SynchronizeLoadStatus();
        return loading;
    }

    private void EditRule(bool create = false)
    {
        if (!CanAcceptCommands || !loaded || (!create && SelectedRule is null)) return;
        ruleDialogActive = true;
        UpdateButtons();
        try
        {
            using var editor = createEditor(create ? null : SelectedRule);
            if (editor.ShowDialog(this) != DialogResult.OK || editor.SavedRule is not { } edited) return;
            var next = rules.ToList();
            int index = next.FindIndex(r => r.Id == edited.Id);
            if (index < 0) next.Add(edited); else next[index] = edited;
            // Finish an editor admitted before Exit; its result must reach the exit confirmation.
            if (CanUseUi && !IsLoading) PersistRules(next);
        }
        finally { ruleDialogActive = false; if (CanUseUi) UpdateButtons(); }
    }

    private void DeleteRule()
    {
        if (!CanAcceptCommands || !loaded || SelectedRule is not { } selected) return;
        ruleDialogActive = true;
        UpdateButtons();
        try
        {
            if (Sift.Forms.AppDialog.Show(this, $"Delete the rule '{selected.Name}'?", "Delete Rule",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (CanUseUi && !IsLoading) PersistRules(rules.Where(r => r.Id != selected.Id).ToList());
        }
        finally { ruleDialogActive = false; if (CanUseUi) UpdateButtons(); }
    }

    private void ToggleRule()
    {
        if (!CanAcceptCommands || !loaded || SelectedRule is not { } selected) return;
        // Başarısız kayıtta ekrandaki kayıt değişmesin diye yeni bir nesne kullanılır.
        var updated = RuleValues.Normalize(selected);
        updated.IsActive = !selected.IsActive;
        SaveRules(rules.Select(r => r.Id == updated.Id ? updated : r).ToList());
    }

    private void SaveRules(List<OrganizationRule> next)
    {
        if (!CanAcceptCommands || !loaded) return;
        PersistRules(next);
    }

    private void PersistRules(List<OrganizationRule> next)
    {
        if (notificationFailure || notificationDepth > 0 || loadOperation.RequiresReload || IsLoading || !CanUseUi || !CanBeginSave()) return;
        Guid? selectedId = SelectedRule?.Id;
        // UI draft and worker snapshot never share mutable rule records or condition lists.
        var draft = next.Select(RuleValues.Normalize).ToList();
        _ = loadOperation.StartSaveAsync(draft,
            () =>
            {
                pendingSaveDraft = draft;
                rules = draft;
                hasUnsavedChanges = true;
                BeginNotifications();
                loadStatusTimer.Start();
                RefreshGrid(selectedId);
                Publish(RepositoryStateChanged, "RepositoryStateChanged (saving)");
                status.Text = "Saving rules… Please wait.";
                status.ForeColor = EspressoTheme.Muted;
            },
            saved =>
            {
                if (!CanUseUi) return;
                try
                {
                    rules = saved;
                    RefreshGrid(selectedId);
                    status.ForeColor = EspressoTheme.Muted;
                    hasUnsavedChanges = notificationFailure;
                }
                catch { rules = draft; hasUnsavedChanges = true; loaded = false; throw; }
            },
            ex =>
            {
                if (!CanUseUi) return;
                rules = draft; hasUnsavedChanges = true; loaded = false;
                RefreshGrid(selectedId);
                status.Text = "Save could not be confirmed. Changes remain in this window. Rules are read-only; Reload requires confirmation to discard them.";
                status.ForeColor = EspressoTheme.Error;
                ShowStorageError(ex);
            },
            () =>
            {
                if (!CanUseUi) return;
                UpdateButtons();
                PublishRulesChanged();
            }, finishAdmittedCommand: ruleDialogActive);
        SynchronizeLoadStatus();
    }

    private void MoveRule(int offset)
    {
        if (!CanAcceptCommands || !loaded || SelectedRule is not { } selected) return;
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
        status.Text = $"{rules.Count} rules • Saved as JSON. Approve file moves in Preview.";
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
            ? "The rules JSON file is invalid or damaged. It has not been changed. Correct the file and reload."
            : "Rules could not be saved or read. The file may have changed outside Sift or be inaccessible. No overwrite was attempted after detecting the problem. Check disk access, then select Reload. Unsaved changes remain in this window.";
        if (!Visible) { status.ForeColor = EspressoTheme.Error; return; }
        Sift.Forms.AppDialog.Show(this, message, "Rule Data Error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            loadOperation.RequestShutdown();
            loadStatusTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
