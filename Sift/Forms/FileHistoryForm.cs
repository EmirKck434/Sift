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
    private readonly Button undoButton = new EspressoButton { Text = "Seçilenleri geri al", AutoSize = true, Enabled = false };
    private readonly Button reload = new EspressoButton { Text = "Geçmişi yeniden yükle", AutoSize = true };
    private readonly Button stop = new EspressoButton { Text = "Kalanları durdur", AutoSize = true, Enabled = false };
    private CancellationTokenSource? cancellation;
    private bool busy;
    private bool loaded;

    public FileHistoryForm(IFileHistoryRepository history, Action<bool> setBusy, Action completed,
        FileUndoService? undo = null, FileHistoryRecoveryService? recovery = null, Func<string, bool>? confirmUndo = null)
    {
        this.history = history;
        this.undo = undo ?? new FileUndoService(history);
        this.recovery = recovery ?? new FileHistoryRecoveryService();
        this.confirmUndo = confirmUndo ?? (message => MessageBox.Show(this, message, "Geri almayı onayla",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
        this.setBusy = setBusy;
        this.completed = completed;
        Text = "İşlem geçmişi ve güvenli geri alma";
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
        layout.Controls.Add(EspressoLayout.Header("İşlem geçmişi", "Yalnızca kayıtlı ve yeniden doğrulanabilen taşımalar geri alınır."), 0, 0);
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
            (nameof(FileHistoryEntry.CreatedUtc), "İşlem zamanı (UTC)", 150),
            (nameof(FileHistoryEntry.OriginText), "İşlem kaynağı", 110),
            (nameof(FileHistoryEntry.FileName), "Dosya adı", 150),
            (nameof(FileHistoryEntry.OriginalPath), "Eski yol", 250),
            (nameof(FileHistoryEntry.MovedPath), "Taşınan yol", 250),
            (nameof(FileHistoryEntry.StatusText), "Durum", 260),
            (nameof(FileHistoryEntry.Detail), "Açıklama", 400)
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
                details.Text = $"{entry.FileName}\r\nEski: {entry.OriginalPath}\r\nTaşınan: {entry.MovedPath}\r\n{entry.StatusText}\r\n{entry.Detail}";
        };
        reload.Click += async (_, _) => await ReloadAsync();
        undoButton.Click += async (_, _) => await UndoAsync();
        stop.Click += (_, _) => { cancellation?.Cancel(); stop.Enabled = false; status.Text = "Durdurma istendi. Tamamlanan geri alma geri çevrilmez; sonuçları bekleyin."; };
        Shown += async (_, _) => await ReloadAsync();
        FormClosing += (_, e) => { if (busy) { e.Cancel = true; status.Text = "İşlem tamamlanmadan pencere kapatılamaz. Gerekirse kalanları durdurun."; } };
        EspressoTheme.Apply(this);
        EspressoTheme.StyleButton(undoButton, primary: true);
    }

    private void UpdateButtons()
    {
        undoButton.Enabled = loaded && !busy && grid.SelectedRows.Cast<DataGridViewRow>()
            .Any(row => row.DataBoundItem is FileHistoryEntry { State: FileHistoryState.Moved, After: not null });
        reload.Enabled = !busy;
        grid.Enabled = !busy;
        stop.Enabled = busy && cancellation is { IsCancellationRequested: false };
    }

    private async Task ReloadAsync()
    {
        if (busy) return;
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
            grid.DataSource = entries;
            grid.ClearSelection();
            grid.CurrentCell = null;
            loaded = true;
            status.Text = $"{entries.Count:N0} kayıt. Belirsiz işlemlerde geri alma kapalıdır. Seçilen dosyalar yeniden doğrulanır.";
            status.ForeColor = EspressoTheme.Muted;
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        {
            loaded = false;
            status.Text = "Geçmiş okunamadı/değerlendirilemedi. Mevcut dosya korunuyor; geri alma kapalı.";
            status.ForeColor = EspressoTheme.Error;
            MessageBox.Show(this, status.Text + "\n" + ex.Message, "Geçmiş hatası", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { busy = false; UpdateButtons(); }
    }

    private async Task UndoAsync()
    {
        if (!undoButton.Enabled || busy) return;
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
            if (!confirmUndo($"Geri alma için seçilen: {selected.Length:N0} dosya.\n\n"
                + "Dosya kimliği/içeriği ve eski konum yeniden doğrulanacak. Değişmiş dosyalar ve dolu eski yollar atlanır. Eksik eski klasör oluşturulmaz.\n\nDosyaları eski konumlarına geri almak istiyor musunuz?")) return;
            attempted = true;
            var result = await Task.Run(() => undo.Execute(selected.Select(e => e.Id).ToArray(), true, token.Token));
            // Reload detayları silmeden önce dosya bazlı gerçek sonuçları sakla.
            details.Text = string.Join("\r\n\r\n", result.Items.Select(i => $"{i.FileName} • "
                + (i.Status == FileUndoStatus.Undone ? "Geri alındı" : i.Status == FileUndoStatus.Failed ? "Başarısız" : "Atlandı") + "\r\n" + i.Detail));
            status.Text = $"Geri alınan: {result.UndoneCount:N0} • Atlanan: {result.SkippedCount:N0} • Başarısız: {result.FailedCount:N0}";
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        {
            status.Text = "Geri alma tamamlanamadı. Bazı dosyalar geri alınmış olabilir; geçmişi yeniden yükleyin. " + ex.Message;
            status.ForeColor = EspressoTheme.Error;
        }
        finally
        {
            cancellation = null;
            busy = false;
            setBusy(false);
            if (attempted) { loaded = false; completed(); } // Aynı eski satırlar tekrar kullanılamaz.
            UpdateButtons();
        }
    }
}
