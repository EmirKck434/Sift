using Sift.Models;
using Sift.Services;

namespace Sift.Forms;

public sealed class AutoOrganizeControl : UserControl
{
    private readonly AutomaticOrganizationController controller;
    private readonly TextBox folderBox = new() { Dock = DockStyle.Top, ReadOnly = true, PlaceholderText = "Choose a folder to monitor" };
    private readonly Button choose = new EspressoButton { Text = UiText.ChooseFolder, AutoSize = true };
    private readonly Button start = new EspressoButton { Text = UiText.Start, AutoSize = true };
    private readonly Button stop = new EspressoButton { Text = UiText.Stop, AutoSize = true, Enabled = false };
    private readonly Label status = new() { Dock = DockStyle.Top, AutoSize = true };
    private readonly Label counts = new() { Dock = DockStyle.Top, AutoSize = true };
    private readonly DataGridView log = new();
    private long renderedRevision = -1;
    private AutomaticEvent? lastEvent;
    private int lastEventCount = -1;
    private bool preparing;
    private bool choosing;
    public bool HasUiOperation => confirming || choosing;
    private bool confirming;
    public bool IsMovingFile => controller.Progress.IsMovingFile;
    public AutomaticState State => controller.Progress.State;
    public event EventHandler? StateChanged;
    public event EventHandler? FilesMoved;

    public AutoOrganizeControl(AutomaticOrganizationController controller)
    {
        this.controller = controller;
        Dock = DockStyle.Fill;
        Font = new Font("Segoe UI", 10);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(EspressoLayout.Header(UiText.AutoOrganize, "Organize new files using your rules while Sift is running."), 0, 0);
        var config = new EspressoCard { Dock = DockStyle.Top, AutoSize = true };
        var controls = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 4 };
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        controls.Controls.Add(new Label { Text = "Monitored Folder • Top-level files only", AutoSize = true, ForeColor = EspressoTheme.Muted }, 0, 0);
        controls.Controls.Add(folderBox, 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 10, 0, 8) };
        actions.Controls.AddRange([choose, start, stop]);
        controls.Controls.Add(actions, 0, 2);
        controls.Controls.Add(counts, 0, 3);
        config.Controls.Add(controls);
        layout.Controls.Add(config, 0, 1);
        var card = new EspressoCard { Dock = DockStyle.Fill };
        log.Dock = DockStyle.Fill; log.ReadOnly = true; log.AutoGenerateColumns = false;
        log.AllowUserToAddRows = log.AllowUserToDeleteRows = false; log.RowHeadersVisible = false;
        log.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        foreach (var (property, title, width) in new[]
        {
            (nameof(AutomaticEvent.Time), "Time", 90), (nameof(AutomaticEvent.FileName), "File", 180),
            (nameof(AutomaticEvent.Status), UiText.Status, 130), (nameof(AutomaticEvent.Detail), UiText.Details, 600)
        }) log.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = property, HeaderText = title, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable });
        log.Columns[0].DefaultCellStyle.Format = "HH:mm:ss";
        card.Controls.Add(log);
        layout.Controls.Add(card, 0, 2);
        layout.Controls.Add(status, 0, 3);
        Controls.Add(layout);
        choose.Click += async (_, _) =>
        {
            if (preparing || choosing || controller.IsClosing) return;
            choosing = true;
            try
            {
                await StopAsync("Auto Organize stopped because the monitored folder is changing.");
                if (controller.IsClosing) return;
                using var dialog = new FolderBrowserDialog { Description = "Choose a source folder to monitor while Sift is running", ShowNewFolderButton = false, UseDescriptionForTitle = true };
                if (dialog.ShowDialog(this) == DialogResult.OK && !controller.IsClosing) { controller.SetFolder(dialog.SelectedPath); folderBox.Text = controller.SelectedFolder; }
                Render(controller.Progress);
            }
            catch (Exception ex) when (FileMoveService.IsHistoryError(ex) || ex is InvalidOperationException)
            { if (!controller.IsClosing) Sift.Forms.AppDialog.Show(this, "Unable to select a folder. " + ex.Message, "Sift"); }
            finally { choosing = false; }
        };
        start.Click += async (_, _) => await StartWithConfirmationAsync();
        stop.Click += async (_, _) => await StopAsync();
        controller.ProgressChanged += OnProgress;
        controller.FilesMoved += OnFilesMoved;
        EspressoTheme.Apply(this);
        EspressoTheme.StyleButton(start, primary: true);
        Render(controller.Progress);
    }

    public async Task StartWithConfirmationAsync(bool resume = false)
    {
        if (controller.IsClosing || !controller.RulesCommandsAvailable || preparing || State is AutomaticState.Starting or AutomaticState.Watching or AutomaticState.Stopping) return;
        preparing = true;
        try
        {
            if (string.IsNullOrWhiteSpace(folderBox.Text))
            { Sift.Forms.AppDialog.Show(this, "Choose a folder to monitor first.", UiText.AutoOrganize); return; }
            confirming = true;
            var consent = Sift.Forms.AppDialog.Show(this, $"Folder to monitor:\n{folderBox.Text}\n\n"
                + "Existing files will not move. New files that are ready and match your rules will be moved and recorded in history without individual confirmation during this session.\n"
                + "Subfolders are not monitored. Files that are not ready or cannot be verified are left unchanged. Download completion cannot be reliably detected for every application.\n\nStart Auto Organize?",
                "Confirm Auto Organize", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            confirming = false;
            if (consent != DialogResult.Yes) return;
            start.Enabled = choose.Enabled = false;
            await controller.StartAsync(confirmed: true, resume: resume);
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex) || ex is InvalidOperationException)
        { if (!controller.IsClosing && !IsDisposed && !Disposing) Sift.Forms.AppDialog.Show(this, "Unable to start monitoring. " + ex.Message, UiText.AutoOrganize, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { confirming = preparing = false; if (!IsDisposed && !Disposing) Render(controller.Progress); }
    }

    public Task StopAsync(string reason = "Monitoring stopped by the user. Select Start to begin a new session.") => controller.StopAsync(reason);
    public void StopForRuleChange() => controller.RulesChanged();

    private void OnProgress(AutomaticProgress progress) => Post(() => Render(progress));
    private void OnFilesMoved() => Post(() => FilesMoved?.Invoke(this, EventArgs.Empty));
    private void Post(Action action)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        try { BeginInvoke((Action)(() => { if (!IsDisposed && !Disposing) action(); })); }
        catch (InvalidOperationException) { /* Pencere kapanırken gelen son bildirim. */ }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (controller is not null) Render(controller.Progress);
    }

    private void Render(AutomaticProgress progress)
    {
        if (progress.Revision < renderedRevision) return;
        renderedRevision = progress.Revision;
        bool running = progress.State is AutomaticState.Starting or AutomaticState.Watching or AutomaticState.Stopping;
        start.Enabled = !controller.IsClosing && controller.RulesCommandsAvailable && !running && !preparing;
        choose.Enabled = !controller.IsClosing && !progress.IsMovingFile && !preparing;
        stop.Enabled = running && progress.State != AutomaticState.Stopping;
        status.Text = progress.Message;
        status.ForeColor = progress.State == AutomaticState.Faulted ? EspressoTheme.Error : EspressoTheme.Muted;
        counts.Text = $"Pending: {progress.Pending:N0} • Moved: {progress.Moved:N0} • Skipped/failed: {progress.Skipped:N0}";
        if (lastEventCount != progress.Events.Count || lastEvent != progress.Events.FirstOrDefault())
        {
            lastEventCount = progress.Events.Count;
            lastEvent = progress.Events.FirstOrDefault();
            log.DataSource = progress.Events.ToList();
            log.ClearSelection(); log.CurrentCell = null;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            controller.ProgressChanged -= OnProgress;
            controller.FilesMoved -= OnFilesMoved;
        }
        base.Dispose(disposing);
    }
}
