using System.Security;
using Sift.Services;
using Sift.Models;
using Sift.Data;

namespace Sift.Forms;

public partial class MainForm : Form
{
    private readonly FileListingService fileListingService = new();
    private readonly FileSortingService fileSortingService = new();
    private List<FileItem> currentFiles = [];
    private FileSortColumn sortColumn = FileSortColumn.Name;
    private bool sortDescending;
    private CancellationTokenSource? scanCancellation;
    private int scanVersion;
    private readonly IRuleRepository ruleRepository;
    private readonly IFileHistoryRepository historyRepository;
    private readonly AutomaticOrganizationController automatic;
    private readonly FileOperationCoordinator coordinator;
    private readonly AppSettingsService? settingsService;
    private readonly bool ownsAutomatic;
    private bool closing, allowStandaloneClose;
    private Task? standaloneExit;
    private RulesControl rulesControl = null!;
    private readonly ExitConfirmationGuard exitConfirmation = new();
    private readonly Func<bool>? confirmUnsavedExit;
    private readonly Func<OrganizationRule?, RuleEditorForm>? ruleEditorFactory;
    private bool systemShutdownRequested;
    private int scanJobs;
    private EspressoTabControl? navigationTabs;
    private readonly Label lifecycleStatus = new() { Dock = DockStyle.Bottom, AutoSize = true, Visible = false, BackColor = EspressoTheme.Surface, ForeColor = EspressoTheme.Warning, Padding = new Padding(12) };

    public MainForm() : this(new JsonRuleRepository()) { }

    public event EventHandler<FormClosingEventArgs>? CloseRequested;
    public event EventHandler? ExitRequested;
    public bool HasUnsavedRuleChanges => rulesControl.HasUnsavedChanges;
    public bool HasModalInteraction => automaticControl.HasUiOperation || previewControl.IsMoving || !Enabled
        || Application.OpenForms.Cast<Form>().Any(f => f != this && f.Visible && (f.Modal || f.Owner == this));
    public void SelectAutomaticScreen() { if (navigationTabs is not null) navigationTabs.SelectedIndex = 3; }
    public Task ConfirmAutomaticStartAsync(bool resume) => automaticControl.StartWithConfirmationAsync(resume);
    public void ShowLifecycleStatus(string text)
    { lifecycleStatus.Text = text; lifecycleStatus.Visible = true; }

    private void HandleClosing(object? sender, FormClosingEventArgs e)
    {
        if (CloseRequested is not null) { CloseRequested(this, e); return; }
        if (e.CloseReason == CloseReason.WindowsShutDown) { RequestShutdown(true); return; }
        if (allowStandaloneClose) return;
        e.Cancel = true;
        if (standaloneExit is not null) return;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        standaloneExit = completion.Task;
        _ = FinishStandaloneExitAsync(completion);
    }
    private async Task FinishStandaloneExitAsync(TaskCompletionSource completion)
    {
        try
        {
            if (!await ConfirmExitAsync(() => systemShutdownRequested)) return;
            await PrepareForExitAsync();
            if (ownsAutomatic) await automatic.DisposeAsync();
            allowStandaloneClose = true; Close();
        }
        catch (Exception ex) { ShowLifecycleStatus("Unable to exit; waiting for file operations. " + ex.Message); }
        finally { standaloneExit = null; completion.TrySetResult(); }
    }

    public async Task<bool> ConfirmExitAsync(Func<bool> systemShutdown)
    {
        automatic.SuspendForExit();
        rulesControl.SuspendCommandsForExit();
        bool approved = false;
        try
        {
            if (rulesControl.IsLoading) ShowLifecycleStatus("Waiting for the rules operation to finish before exiting Sift…");
            await rulesControl.WaitForIdleAsync();
            if (IsDisposed || Disposing) return false;
            rulesControl.SynchronizeLoadStatus();
            // A modal editor may still produce an unsaved change when it finishes.
            // Do not disable controls or begin shutdown until that result and consent are known.
            while (!systemShutdown() && (rulesControl.HasActiveDialog
                || Application.OpenForms.Cast<Form>().Any(f => f != this && f.Visible && f.Modal)))
            {
                ShowLifecycleStatus("Finish the open dialog before exiting Sift.");
                await Task.Delay(40);
                if (IsDisposed) return false;
            }
            // An editor admitted before Exit may have started its save while closing the dialog.
            await rulesControl.WaitForIdleAsync();
            if (IsDisposed || Disposing) return false;
            rulesControl.SynchronizeLoadStatus();
            if (systemShutdown()) { approved = true; return true; }
            approved = exitConfirmation.Confirm(HasUnsavedRuleChanges, () =>
                confirmUnsavedExit?.Invoke() ?? (AppDialog.Show(this, "You have unsaved rule changes. Exit Sift and discard them?",
                    "Exit Sift", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) == DialogResult.Yes));
            if (systemShutdown()) { approved = true; return true; }
            if (!approved) ShowLifecycleStatus("Exit cancelled. Your unsaved rule changes are still available in Rules.");
            return approved;
        }
        finally
        {
            if (!approved && !closing && !IsDisposed && !Disposing)
            {
                rulesControl.ResumeAfterCancelledExit();
                automatic.ResumeAfterCancelledExit();
            }
        }
    }
    public Task WaitForRulesIdleAsync() => rulesControl.WaitForIdleAsync();
    public void RequestShutdown(bool systemShutdown = false)
    {
        systemShutdownRequested |= systemShutdown;
        closing = true;
        rulesControl.RequestShutdown();
        automatic.RequestShutdown(); coordinator.BeginShutdown();
        scanCancellation?.Cancel(); previewControl.RequestShutdown(systemShutdown);
        foreach (var history in OwnedForms.OfType<FileHistoryForm>()) history.RequestShutdown(systemShutdown);
        if (!systemShutdown)
        {
            ShowLifecycleStatus("Sift is closing. Waiting for active moves, Undo and history writes. Please respond to any open confirmation dialog.");
            foreach (Control control in Controls) if (control != lifecycleStatus) control.Enabled = false;
        }
    }
    public async Task PrepareForExitAsync()
    {
        RequestShutdown();
        await automatic.StopAsync("Exiting Sift; pending tasks have been cancelled.");
        await rulesControl.WaitForIdleAsync();
        foreach (var history in OwnedForms.OfType<FileHistoryForm>().ToArray())
        { await history.WaitForIdleAsync(); history.Close(); }
        // Diğer modal düzenleme pencereleri dosya taşımaz. Açık modal pencere
        // kullanıcı tarafından kapatılana kadar UI mesaj döngüsü canlı kalır.
        while (automaticControl.HasUiOperation || OwnedForms.Any(f => f.Visible && f.Modal)) await Task.Delay(40);
        await previewControl.WaitForIdleAsync();
        while (scanJobs > 0) await Task.Delay(40);
        await coordinator.WaitForIdleAsync();
    }

    public MainForm(IRuleRepository ruleRepository, IFileHistoryRepository? historyRepository = null,
        AutomaticOrganizationController? automatic = null, FileOperationCoordinator? coordinator = null, AppSettingsService? settings = null,
        Func<bool>? confirmUnsavedExit = null, Func<OrganizationRule?, RuleEditorForm>? ruleEditorFactory = null)
    {
        this.ruleEditorFactory = ruleEditorFactory;
        this.confirmUnsavedExit = confirmUnsavedExit;
        this.ruleRepository = ruleRepository;
        this.historyRepository = historyRepository ?? new JsonFileHistoryRepository();
        this.coordinator = coordinator ?? new FileOperationCoordinator();
        this.automatic = automatic ?? new AutomaticOrganizationController(ruleRepository, this.historyRepository, this.coordinator);
        ownsAutomatic = automatic is null;
        settingsService = settings;
        InitializeComponent();
        Controls.Add(lifecycleStatus); lifecycleStatus.BringToFront();
        Layout += (_, _) => lifecycleStatus.MaximumSize = new Size(Math.Max(1, ClientSize.Width), 0);
        Shown += async (_, _) => await previewControl.InspectHistoryAsync();
        FormClosed += (_, _) => scanCancellation?.Cancel();
        Disposed += (_, _) => scanCancellation?.Cancel();
        FormClosing += HandleClosing;
        Disposed += (_, _) => { if (ownsAutomatic) this.automatic.RequestShutdown(); };
    }

    private async void SelectFolderButton_Click(object? sender, EventArgs e)
    {
        if (closing || previewControl.IsMoving || automaticControl.IsMovingFile) return;
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose a folder to view its files.",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        if (closing || previewControl.IsMoving || automaticControl.IsMovingFile) return;

        folderPathTextBox.Text = dialog.SelectedPath;
        await RefreshFilesAsync();
    }

    private async void ScanOptions_Changed(object? sender, EventArgs e)
    {
        if (closing || previewControl.IsMoving || automaticControl.IsMovingFile) return;
        UpdatePreviewSource();
        await RefreshFilesAsync();
    }

    private void UpdatePreviewSource() => previewControl.SetSource(folderPathTextBox.Text,
        new ScanOptions(showHiddenCheckBox.Checked, includeSubfoldersCheckBox.Checked));

    private async Task RefreshFilesAsync()
    {
        if (closing || string.IsNullOrWhiteSpace(folderPathTextBox.Text)) return;
        scanCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        scanCancellation = cancellation;
        scanJobs++;
        int version = ++scanVersion;
        string path = folderPathTextBox.Text;
        var options = new ScanOptions(showHiddenCheckBox.Checked, includeSubfoldersCheckBox.Checked);
        filesGrid.DataSource = null;
        currentFiles = [];
        statusLabel.Text = "Loading files…";

        try
        {
            // Dosya sistemi okuması UI iş parçacığını meşgul etmez.
            var result = await Task.Run(() => fileListingService.Scan(path, options, cancellation.Token));
            if (closing || IsDisposed || Disposing || version != scanVersion)
                return;

            currentFiles = result.Files;
            BindSortedFiles();
            statusLabel.Text = $"{result.Files.Count:N0} files • Skipped (unreadable): {result.SkippedItems:N0}"
                + (result.Files.Count == 0 ? " • No files match the scan options." : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            if (closing || IsDisposed || Disposing || version != scanVersion)
                return;

            statusLabel.Text = "Unable to list files. Try another folder.";
            string message = ex is UnauthorizedAccessException or SecurityException
                ? "You do not have permission to access this folder or its files. Choose another folder."
                : "Unable to read folder or file information. The folder may be unavailable, or a file may have changed during scanning. Try again.";
            if (!Visible) { ShowLifecycleStatus(message); return; }
            Sift.Forms.AppDialog.Show(this, message, "Unable to Read Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            scanJobs--;
            if (version == scanVersion) scanCancellation = null;
        }
    }

    private void FilesGrid_ColumnHeaderMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.ColumnIndex < 0 || e.Button != MouseButtons.Left) return;
        var selected = GetSortColumn(filesGrid.Columns[e.ColumnIndex]);
        sortDescending = selected == sortColumn && !sortDescending;
        sortColumn = selected;
        BindSortedFiles();
    }

    private static FileSortColumn GetSortColumn(DataGridViewColumn column) => column.DataPropertyName switch
    {
        nameof(FileItem.Extension) => FileSortColumn.Extension,
        nameof(FileItem.DisplaySize) => FileSortColumn.Size,
        nameof(FileItem.LastModified) => FileSortColumn.LastModified,
        nameof(FileItem.Location) => FileSortColumn.Location,
        _ => FileSortColumn.Name
    };

    private void BindSortedFiles()
    {
        filesGrid.DataSource = fileSortingService.Sort(currentFiles, sortColumn, sortDescending);
        filesGrid.ClearSelection();
        filesGrid.CurrentCell = null;
        foreach (DataGridViewColumn column in filesGrid.Columns)
        {
            // Başlık metni/hizası korunur; varsayılan küçük ok yerine metin oku kullanılır.
            string title = column.HeaderText.TrimEnd(' ', '▲', '▼');
            bool sorted = GetSortColumn(column) == sortColumn;
            column.HeaderCell.SortGlyphDirection = SortOrder.None;
            column.HeaderText = sorted ? $"{title}  {(sortDescending ? "▼" : "▲")}" : title;
            column.HeaderCell.ToolTipText = sorted
                ? $"{title}: {(sortDescending ? "descending" : "ascending")} order. Click to reverse the sort order."
                : $"Click to sort by {title}.";
        }
    }
}
