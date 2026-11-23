using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Forms;

public sealed class FileHistoryForm : Form
{
    private readonly IFileHistoryRepository history;
    private readonly FileUndoService undo;
    private readonly FileHistoryRecoveryService recovery;
    private readonly Func<string, bool> confirmUndo;
    private readonly Action<bool> setBusy;
    private readonly Action completed;
    private readonly DataGridView grid = new();
    private readonly Label status = new() { AutoSize = true, Dock = DockStyle.Top };
    private readonly EspressoDetailsBox details = new() { Dock = DockStyle.Fill };
    private readonly Button undoButton = new EspressoButton { Text = UiText.UndoSelected, AutoSize = true, Enabled = false };
    private readonly Button reload = new EspressoButton { Text = UiText.ReloadHistory, AutoSize = true };
    private readonly Button stop = new EspressoButton { Text = UiText.StopRemaining, AutoSize = true, Enabled = false };
    private CancellationTokenSource? cancellation;
    private bool busy;
    private bool loaded;
    private bool closing;
    private bool systemClosing;
    public bool HasPendingOperation => busy;
    public void RequestShutdown(bool systemShutdown = false)
    { closing = true; systemClosing = systemShutdown; cancellation?.Cancel(); UpdateButtons(); }
    public async Task WaitForIdleAsync() { while (busy) await Task.Delay(40); }

    public FileHistoryForm(IFileHistoryRepository history, Action<bool> setBusy, Action completed,
        FileUndoService? undo = null, FileHistoryRecoveryService? recovery = null, Func<string, bool>? confirmUndo = null)
    {
        this.history = history;
        this.undo = undo ?? new FileUndoService(history);
        this.recovery = recovery ?? new FileHistoryRecoveryService();
        this.confirmUndo = confirmUndo ?? (message => Sift.Forms.AppDialog.Show(this, message, "Confirm Undo",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
        this.setBusy = setBusy;
        this.completed = completed;
        Text = "History and Safe Undo";
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(980, 640);
        MinimumSize = new Size(700, 500);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(EspressoLayout.Header(UiText.History, "Only recorded moves that can be verified again are eligible for Undo."), 0, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        actions.Controls.AddRange([undoButton, reload, stop]);
        layout.Controls.Add(actions, 0, 1);
        var card = new EspressoCard { Dock = DockStyle.Fill };
        grid.Dock = DockStyle.Fill;
        grid.AutoGenerateColumns = false;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = true;
        foreach (var (property, title, width) in new[]
        {
            (nameof(FileHistoryEntry.CreatedUtc), "Time (UTC)", 150),
            (nameof(FileHistoryEntry.OriginText), "Origin", 110),
            (nameof(FileHistoryEntry.FileName), UiText.FileName, 150),
            (nameof(FileHistoryEntry.OriginalPath), "Original Path", 250),
            (nameof(FileHistoryEntry.MovedPath), "Moved Path", 250),
            (nameof(FileHistoryEntry.StatusText), UiText.Status, 260),
            (nameof(FileHistoryEntry.Detail), UiText.Details, 400)
        }) grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = property, HeaderText = title, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns[0].DefaultCellStyle.Format = "dd.MM.yyyy HH:mm";
        card.Controls.Add(grid);
        layout.Controls.Add(card, 0, 2);
        layout.Controls.Add(details, 0, 3);
        layout.Controls.Add(status, 0, 4);
        Controls.Add(layout);
        grid.SelectionChanged += (_, _) =>
        {
            UpdateButtons();
            if (grid.CurrentRow?.DataBoundItem is FileHistoryEntry entry)
                details.Text = $"{entry.FileName}\r\nOriginal: {entry.OriginalPath}\r\nMoved to: {entry.MovedPath}\r\n{entry.StatusText}\r\n{entry.Detail}";
        };
        reload.Click += async (_, _) => await ReloadAsync();
        undoButton.Click += async (_, _) => await UndoAsync();
        stop.Click += (_, _) => { cancellation?.Cancel(); stop.Enabled = false; status.Text = "Stop requested. Completed Undo operations will not be reversed. Please wait for the results."; };
        Shown += async (_, _) => await ReloadAsync();
        FormClosing += (_, e) =>
        {
            if (systemClosing || e.CloseReason == CloseReason.WindowsShutDown) { RequestShutdown(true); return; }
            if (busy) { e.Cancel = true; status.Text = "This window cannot close until the operation finishes. You can stop the remaining files."; }
        };
        EspressoTheme.Apply(this);
        EspressoTheme.StyleButton(undoButton, primary: true);
    }

    private void UpdateButtons()
    {
        if (IsDisposed || Disposing) return;
        undoButton.Enabled = !closing && loaded && !busy && grid.SelectedRows.Cast<DataGridViewRow>()
            .Any(row => row.DataBoundItem is FileHistoryEntry { State: FileHistoryState.Moved, After: not null });
        reload.Enabled = !closing && !busy;
        grid.Enabled = !busy;
        stop.Enabled = busy && cancellation is { IsCancellationRequested: false };
    }

    private async Task ReloadAsync()
    {
        if (closing || busy) return;
        busy = true;
        UpdateButtons();
        try
        {
            var entries = await Task.Run(() =>
            {
                using var session = history.Open();
                recovery.Inspect(session);
                return session.Entries.OrderByDescending(e => e.CreatedUtc).ToList();
            });
            if (IsDisposed || Disposing) return;
            grid.DataSource = entries;
            grid.ClearSelection();
            grid.CurrentCell = null;
            loaded = true;
            status.Text = $"{entries.Count:N0} records. Undo is disabled for uncertain operations. Selected files will be checked again.";
            status.ForeColor = EspressoTheme.Muted;
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        {
            if (IsDisposed || Disposing) return;
            loaded = false;
            status.Text = "Unable to read or review history. The existing file is preserved; Undo is disabled.";
            status.ForeColor = EspressoTheme.Error;
            if (!closing) Sift.Forms.AppDialog.Show(this, status.Text + "\n" + ex.Message, "History Error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { busy = false; UpdateButtons(); }
    }

    private async Task UndoAsync()
    {
        if (closing || !undoButton.Enabled || busy) return;
        var selected = grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.DataBoundItem).OfType<FileHistoryEntry>()
            .Where(e => e.State == FileHistoryState.Moved && e.After is not null).ToArray();
        if (selected.Length == 0) return;
        using var token = new CancellationTokenSource();
        cancellation = token;
        busy = true;
        UpdateButtons();
        bool attempted = false;
        try
        {
            setBusy(true);
            if (!confirmUndo($"Selected for Undo: {selected.Length:N0} files.\n\n"
                + "File identity, contents and original locations will be checked again. Changed files and occupied original paths are skipped. Missing original folders will not be created.\n\nRestore these files to their original locations?")) return;
            if (closing || token.IsCancellationRequested) return;
            attempted = true;
            var result = await Task.Run(() => undo.Execute(selected.Select(e => e.Id).ToArray(), true, token.Token));
            if (IsDisposed || Disposing) return;
            // Reload detayları silmeden önce dosya bazlı gerçek sonuçları sakla.
            details.Text = string.Join("\r\n\r\n", result.Items.Select(i => $"{i.FileName} • "
                + (i.Status == FileUndoStatus.Undone ? UiText.Undone : i.Status == FileUndoStatus.Failed ? UiText.Failed : UiText.Skipped) + "\r\n" + i.Detail));
            status.Text = $"Undone: {result.UndoneCount:N0} • Skipped: {result.SkippedCount:N0} • Failed: {result.FailedCount:N0}";
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        {
            status.Text = "Undo could not be completed. Some files may have been restored; reload history. " + ex.Message;
            status.ForeColor = EspressoTheme.Error;
        }
        finally
        {
            cancellation = null;
            busy = false;
            setBusy(false);
            if (attempted && !IsDisposed && !Disposing) { loaded = false; completed(); } // Aynı eski satırlar tekrar kullanılamaz.
            UpdateButtons();
        }
    }
}
