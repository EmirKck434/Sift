using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Forms;

public sealed class AutoOrganizeControl : UserControl
{
    private readonly AutomaticOrganizationService service;
    private readonly TextBox folderBox = new() { Dock = DockStyle.Top, ReadOnly = true, PlaceholderText = "İzlenecek klasörü seçin" };
    private readonly Button choose = new EspressoButton { Text = "Klasör seç", AutoSize = true };
    private readonly Button start = new EspressoButton { Text = "Başlat", AutoSize = true };
    private readonly Button stop = new EspressoButton { Text = "Durdur", AutoSize = true, Enabled = false };
    private readonly Label status = new() { Dock = DockStyle.Top, AutoSize = true };
    private readonly Label counts = new() { Dock = DockStyle.Top, AutoSize = true };
    private readonly DataGridView log = new();
    private long renderedRevision = -1;
    private AutomaticEvent? lastEvent;
    private int lastEventCount = -1;
    private bool preparing;
    public bool IsMovingFile => service.GetProgress().IsMovingFile;
    public AutomaticState State => service.GetProgress().State;
    public event EventHandler? StateChanged;
    public event EventHandler? FilesMoved;

    public AutoOrganizeControl(IRuleRepository rules, IFileHistoryRepository history)
    {
        service = new AutomaticOrganizationService(rules, history);
        Dock = DockStyle.Fill;
        Font = new Font("Segoe UI", 10);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(EspressoLayout.Header("Otomatik Düzenleme", "Sift açıkken yeni dosyaları kurallarına göre düzenle."), 0, 0);
        var config = new EspressoCard { Dock = DockStyle.Top, AutoSize = true };
        var controls = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 4 };
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        controls.Controls.Add(new Label { Text = "İzlenen klasör • yalnızca doğrudan içeriği", AutoSize = true, ForeColor = EspressoTheme.Muted }, 0, 0);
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
            (nameof(AutomaticEvent.Time), "Saat", 90), (nameof(AutomaticEvent.FileName), "Dosya", 180),
            (nameof(AutomaticEvent.Status), "Durum", 130), (nameof(AutomaticEvent.Detail), "Açıklama", 600)
        }) log.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = property, HeaderText = title, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable });
        log.Columns[0].DefaultCellStyle.Format = "HH:mm:ss";
        card.Controls.Add(log);
        layout.Controls.Add(card, 0, 2);
        layout.Controls.Add(status, 0, 3);
        Controls.Add(layout);
        choose.Click += async (_, _) =>
        {
            if (preparing) return;
            await StopAsync("İzlenen klasör değiştirilecek; otomatik düzenleme durduruldu.");
            using var dialog = new FolderBrowserDialog { Description = "Sift açıkken izlenecek kaynak klasörü seçin", ShowNewFolderButton = false, UseDescriptionForTitle = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) folderBox.Text = dialog.SelectedPath;
            Render(service.GetProgress());
        };
        start.Click += async (_, _) =>
        {
            if (preparing || State is AutomaticState.Starting or AutomaticState.Watching or AutomaticState.Stopping) return;
            if (string.IsNullOrWhiteSpace(folderBox.Text))
            { MessageBox.Show(this, "Önce izlenecek bir klasör seçin.", "Otomatik düzenleme"); return; }
            if (MessageBox.Show(this, $"İzlenecek klasör:\n{folderBox.Text}\n\n"
                + "Başlangıç dosyaları taşınmayacak. Sonradan gelen, hazır ve kurallarla eşleşen dosyalar bu oturumda tek tek ayrıca onay sorulmadan taşınacak ve geçmişe kaydedilecek.\n"
                + "Alt klasörler izlenmez. Hazır olmayan veya doğrulanamayan dosyaya dokunulmaz. Her programın indirme tamamlanması kesin olarak saptanamaz.\n\nOtomatik düzenlemeyi başlatmak istiyor musunuz?",
                "Otomatik taşımayı onayla", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            preparing = true; start.Enabled = choose.Enabled = false;
            try { await service.StartAsync(folderBox.Text, isConfirmed: true); }
            catch (Exception ex) when (FileMoveService.IsHistoryError(ex) || ex is InvalidOperationException)
            { MessageBox.Show(this, "İzleme başlatılamadı. " + ex.Message, "Otomatik düzenleme", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { preparing = false; Render(service.GetProgress()); }
        };
        stop.Click += async (_, _) => await StopAsync();
        service.ProgressChanged += OnProgress;
        service.FilesMoved += OnFilesMoved;
        EspressoTheme.Apply(this);
        EspressoTheme.StyleButton(start, primary: true);
        Render(service.GetProgress());
    }

    public Task StopAsync(string reason = "Kullanıcı izlemeyi durdurdu; yeniden Başlat gerekir.") => service.StopAsync(reason);
    public void StopForRuleChange() => service.RequestStop("Kurallar veya kural öncelikleri değişti; izleme durduruldu.");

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
        if (service is not null) Render(service.GetProgress());
    }

    private void Render(AutomaticProgress progress)
    {
        if (progress.Revision < renderedRevision) return;
        renderedRevision = progress.Revision;
        bool running = progress.State is AutomaticState.Starting or AutomaticState.Watching or AutomaticState.Stopping;
        start.Enabled = !running && !preparing;
        choose.Enabled = !progress.IsMovingFile && !preparing;
        stop.Enabled = running && progress.State != AutomaticState.Stopping;
        status.Text = progress.Message;
        status.ForeColor = progress.State == AutomaticState.Faulted ? EspressoTheme.Error : EspressoTheme.Muted;
        counts.Text = $"Bekleyen: {progress.Pending:N0} • Taşınan: {progress.Moved:N0} • Atlanan/başarısız: {progress.Skipped:N0}";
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
            service.ProgressChanged -= OnProgress;
            service.FilesMoved -= OnFilesMoved;
            service.RequestStop("Pencere kapatıldı; izleme durduruldu.");
            _ = service.DisposeAsync().AsTask();
        }
        base.Dispose(disposing);
    }
}
