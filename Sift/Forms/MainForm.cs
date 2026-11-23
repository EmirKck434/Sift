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
    private bool closingAfterWatchStop;

    public MainForm() : this(new JsonRuleRepository()) { }

    public MainForm(IRuleRepository ruleRepository, IFileHistoryRepository? historyRepository = null)
    {
        this.ruleRepository = ruleRepository;
        this.historyRepository = historyRepository ?? new JsonFileHistoryRepository();
        InitializeComponent();
        Shown += async (_, _) => await previewControl.InspectHistoryAsync();
        FormClosed += (_, _) => scanCancellation?.Cancel();
        Disposed += (_, _) => scanCancellation?.Cancel();
        FormClosing += async (_, e) =>
        {
            if (previewControl.IsMoving)
            {
                e.Cancel = true;
                MessageBox.Show(this, "Taşıma veya geri alma sürüyor. Pencereyi kapatmadan önce işlemin bitmesini bekleyin.",
                    "İşlem sürüyor", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (automaticControl.State is AutomaticState.Starting or AutomaticState.Watching or AutomaticState.Stopping)
            {
                e.Cancel = true;
                if (closingAfterWatchStop) return;
                closingAfterWatchStop = true;
                await automaticControl.StopAsync("Pencere kapatılıyor; izleme ve bekleyen işler durduruldu.");
                closingAfterWatchStop = false;
                if (!IsDisposed) Close();
            }
        };
    }

    private async void SelectFolderButton_Click(object? sender, EventArgs e)
    {
        if (previewControl.IsMoving || automaticControl.IsMovingFile) return;
        using var dialog = new FolderBrowserDialog
        {
            Description = "Dosyalarını listelemek istediğiniz klasörü seçin.",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        if (previewControl.IsMoving || automaticControl.IsMovingFile) return;

        folderPathTextBox.Text = dialog.SelectedPath;
        await RefreshFilesAsync();
    }

    private async void ScanOptions_Changed(object? sender, EventArgs e)
    {
        if (previewControl.IsMoving || automaticControl.IsMovingFile) return;
        UpdatePreviewSource();
        await RefreshFilesAsync();
    }

    private void UpdatePreviewSource() => previewControl.SetSource(folderPathTextBox.Text,
        new ScanOptions(showHiddenCheckBox.Checked, includeSubfoldersCheckBox.Checked));

    private async Task RefreshFilesAsync()
    {
        if (string.IsNullOrWhiteSpace(folderPathTextBox.Text)) return;
        scanCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        scanCancellation = cancellation;
        int version = ++scanVersion;
        string path = folderPathTextBox.Text;
        var options = new ScanOptions(showHiddenCheckBox.Checked, includeSubfoldersCheckBox.Checked);
        filesGrid.DataSource = null;
        currentFiles = [];
        statusLabel.Text = "Dosyalar okunuyor…";

        try
        {
            // Dosya sistemi okuması UI iş parçacığını meşgul etmez.
            var result = await Task.Run(() => fileListingService.Scan(path, options, cancellation.Token));
            if (IsDisposed || Disposing || version != scanVersion)
                return;

            currentFiles = result.Files;
            BindSortedFiles();
            statusLabel.Text = $"Toplam {result.Files.Count:N0} dosya • Okunamadığı için atlanan: {result.SkippedItems:N0}"
                + (result.Files.Count == 0 ? " • Seçeneklere uygun dosya bulunamadı." : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            if (IsDisposed || Disposing || version != scanVersion)
                return;

            statusLabel.Text = "Dosyalar listelenemedi. Başka bir klasör seçebilirsiniz.";
            string message = ex is UnauthorizedAccessException or SecurityException
                ? "Bu klasöre veya içindeki dosyalara erişim izniniz yok. Erişebildiğiniz başka bir klasör seçin."
                : "Klasör veya dosya bilgileri okunamadı. Klasör kaldırılmış, bağlantısı kesilmiş veya bir dosya listeleme sırasında değişmiş olabilir. Tekrar deneyin.";
            MessageBox.Show(this, message, "Klasör okunamadı", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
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
                ? $"{title}: {(sortDescending ? "azalan" : "artan")} sıralama. Yönü değiştirmek için tıklayın."
                : $"{title} sütununa göre sıralamak için tıklayın.";
        }
    }
}
