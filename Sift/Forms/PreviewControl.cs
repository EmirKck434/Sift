using System.Security;
using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Forms;

public sealed class PreviewControl : UserControl
{
    private readonly IRuleRepository repository;
    private readonly PreviewService previewService = new();
    private readonly Button generateButton;
    private readonly Label sourceLabel;
    private readonly Label stateLabel;
    private readonly Label summaryLabel;
    private readonly DataGridView grid;
    private string sourceFolder = "";
    private ScanOptions scanOptions = new();
    private CancellationTokenSource? previewCancellation;
    private int version;
    private List<PreviewItem> items = [];
    private string sortProperty = nameof(PreviewItem.FileName);
    private bool sortDescending;

    public bool IsStale { get; private set; } = true;

    public PreviewControl(IRuleRepository repository)
    {
        this.repository = repository;
        BackColor = Color.FromArgb(245, 247, 250);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sourceLabel = new Label { Text = "Kaynak: Dosyalar sekmesinden bir klasör seçin.", AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12) };
        generateButton = new Button
        {
            Text = "Önizlemeyi oluştur", AutoSize = true, BackColor = Color.FromArgb(37, 99, 235),
            ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 0, 12)
        };
        generateButton.FlatAppearance.BorderSize = 0;
        generateButton.Click += async (_, _) => await GeneratePreviewAsync();
        stateLabel = new Label
        {
            Text = "Önizleme oluşturulmadı. Bu bölüm dosyalarınızı değiştirmez.",
            AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12)
        };
        grid = new DataGridView
        {
            Dock = DockStyle.Fill, AutoGenerateColumns = false, ReadOnly = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            AllowUserToResizeColumns = true, RowHeadersVisible = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            EnableHeadersVisualStyles = false, ColumnHeadersHeight = 38,
            AccessibleName = "Salt okunur kural önizlemesi"
        };
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(226, 232, 240);
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(219, 234, 254);
        grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(30, 41, 59);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
        grid.RowTemplate.Height = 32;
        AddColumn(nameof(PreviewItem.FileName), "Dosya adı", 170);
        AddColumn(nameof(PreviewItem.CurrentLocation), "Mevcut konum", 240);
        AddColumn(nameof(PreviewItem.RuleName), "Eşleşen kural", 170);
        AddColumn(nameof(PreviewItem.TargetFolder), "Hedef klasör", 240);
        AddColumn(nameof(PreviewItem.StatusText), "İşlem durumu", 215);
        AddColumn(nameof(PreviewItem.Detail), "Açıklama", 400);
        grid.ColumnHeaderMouseClick += Grid_ColumnHeaderMouseClick;
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not PreviewItem item) return;
            if (item.Status == PreviewStatus.Conflict) e.CellStyle!.ForeColor = Color.FromArgb(155, 45, 35);
        };
        summaryLabel = new Label { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0), Text = "Henüz sonuç yok." };
        layout.Controls.Add(sourceLabel, 0, 0);
        layout.Controls.Add(generateButton, 0, 1);
        layout.Controls.Add(stateLabel, 0, 2);
        layout.Controls.Add(grid, 0, 3);
        layout.Controls.Add(summaryLabel, 0, 4);
        Controls.Add(layout);
    }

    private void AddColumn(string property, string title, int width) => grid.Columns.Add(new DataGridViewTextBoxColumn
    {
        DataPropertyName = property, HeaderText = title, Width = width, MinimumWidth = 80,
        SortMode = DataGridViewColumnSortMode.Programmatic
    });

    public void SetSource(string folder, ScanOptions options)
    {
        if (string.Equals(sourceFolder, folder, StringComparison.OrdinalIgnoreCase) && scanOptions == options) return;
        sourceFolder = folder;
        scanOptions = options;
        sourceLabel.Text = string.IsNullOrWhiteSpace(folder) ? "Kaynak: Dosyalar sekmesinden bir klasör seçin."
            : $"Kaynak: {folder}\nAlt klasörler: {(options.IncludeSubfolders ? "açık" : "kapalı")} • Gizli/sistem dosyaları: {(options.ShowHidden ? "göster" : "gizle")}";
        InvalidatePreview("Kaynak klasör veya tarama seçenekleri değişti.");
    }

    public void InvalidatePreview(string reason)
    {
        version++;
        previewCancellation?.Cancel();
        IsStale = true;
        items = [];
        grid.DataSource = null;
        summaryLabel.Text = "Güncel sonuç yok.";
        stateLabel.Text = "Önizleme güncel değil. " + reason + " Önizlemeyi yeniden oluşturun.";
        stateLabel.ForeColor = Color.FromArgb(130, 80, 20);
    }

    private async Task GeneratePreviewAsync()
    {
        InvalidatePreview("Yeni önizleme istendi.");
        if (string.IsNullOrWhiteSpace(sourceFolder))
        {
            stateLabel.Text = "Önce Dosyalar sekmesinden bir kaynak klasör seçin.";
            return;
        }
        int requestedVersion = version;
        string folder = sourceFolder;
        var options = scanOptions;
        using var cancellation = new CancellationTokenSource();
        previewCancellation = cancellation;
        stateLabel.Text = "Önizleme hesaplanıyor… Dosyalar yalnızca okunuyor.";
        stateLabel.ForeColor = ForeColor;
        try
        {
            // Klasör yeniden taranır; Dosyalar tablosundaki eski bilgiler plan olarak kullanılmaz.
            var result = await Task.Run(() => previewService.Create(folder, options, repository.Load(), cancellation.Token));
            if (IsDisposed || Disposing || requestedVersion != version) return;
            items = result.Items.ToList();
            BindItems();
            IsStale = false;
            stateLabel.Text = result.Notice.Length > 0 ? result.Notice
                : "Önizleme hazır • Yalnızca anlık plan; hiçbir dosya taşınmadı. Diskte değişiklik yaptıysanız yeniden oluşturun.";
            summaryLabel.Text = $"İncelenen: {result.TotalCount:N0} • Eşleşen: {result.MatchedCount:N0} • Çakışma: {result.ConflictCount:N0} • Eşleşmeyen: {result.UnmatchedCount:N0}\n"
                + $"Atlanan: {result.SkippedCount:N0} • Taramada okunamayan öğe: {result.UnreadableItems:N0}";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException or ArgumentException or NotSupportedException)
        {
            if (IsDisposed || Disposing || requestedVersion != version) return;
            stateLabel.Text = ex is JsonException
                ? "Kurallar okunamadı: JSON bozuk veya geçersiz. Kurallar sekmesinden kontrol edin."
                : "Önizleme oluşturulamadı. Kaynak klasörü, kuralları ve erişim izinlerini kontrol edin. " + ex.Message;
            stateLabel.ForeColor = Color.FromArgb(155, 45, 35);
        }
        finally { if (ReferenceEquals(previewCancellation, cancellation)) previewCancellation = null; }
    }

    private void Grid_ColumnHeaderMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.ColumnIndex < 0 || e.Button != MouseButtons.Left) return;
        string property = grid.Columns[e.ColumnIndex].DataPropertyName;
        sortDescending = property == sortProperty && !sortDescending;
        sortProperty = property;
        BindItems();
    }

    private void BindItems()
    {
        Func<PreviewItem, string> key = sortProperty switch
        {
            nameof(PreviewItem.CurrentLocation) => i => i.CurrentLocation,
            nameof(PreviewItem.RuleName) => i => i.RuleName,
            nameof(PreviewItem.TargetFolder) => i => i.TargetFolder,
            nameof(PreviewItem.StatusText) => i => i.StatusText,
            nameof(PreviewItem.Detail) => i => i.Detail,
            _ => i => i.FileName
        };
        var ordered = sortDescending ? items.OrderByDescending(key, StringComparer.CurrentCultureIgnoreCase)
            : items.OrderBy(key, StringComparer.CurrentCultureIgnoreCase);
        grid.DataSource = ordered.ThenBy(i => i.SourcePath, StringComparer.CurrentCultureIgnoreCase).ToList();
        grid.ClearSelection();
        grid.CurrentCell = null;
        foreach (DataGridViewColumn column in grid.Columns)
        {
            string title = column.HeaderText.TrimEnd(' ', '▲', '▼');
            column.HeaderText = column.DataPropertyName == sortProperty ? $"{title}  {(sortDescending ? "▼" : "▲")}" : title;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) previewCancellation?.Cancel();
        base.Dispose(disposing);
    }
}
