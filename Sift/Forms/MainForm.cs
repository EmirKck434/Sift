using System.Security;
using Sift.Services;

namespace Sift.Forms;

public partial class MainForm : Form
{
    private readonly FileListingService fileListingService = new();

    public MainForm()
    {
        InitializeComponent();
    }

    private async void SelectFolderButton_Click(object? sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Dosyalarını listelemek istediğiniz klasörü seçin.",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        folderPathTextBox.Text = dialog.SelectedPath;
        filesGrid.DataSource = null;
        selectFolderButton.Enabled = false;
        statusLabel.Text = "Dosyalar okunuyor…";
        UseWaitCursor = true;

        try
        {
            // Dosya sistemi okuması UI iş parçacığını meşgul etmez.
            var files = await Task.Run(() => fileListingService.GetFiles(dialog.SelectedPath));
            if (IsDisposed || Disposing)
                return;

            filesGrid.DataSource = files;
            statusLabel.Text = files.Count == 0
                ? "Bu klasörde dosya bulunmuyor. Alt klasörler taranmaz."
                : $"{files.Count:N0} dosya listelendi • Yalnızca doğrudan klasör içeriği";

            if (files.Count == 0)
                MessageBox.Show(this, "Seçilen klasörde dosya bulunmuyor. Alt klasörler taranmaz.",
                    "Boş klasör", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            if (IsDisposed || Disposing)
                return;

            statusLabel.Text = "Dosyalar listelenemedi. Başka bir klasör seçebilirsiniz.";
            string message = ex is UnauthorizedAccessException or SecurityException
                ? "Bu klasöre veya içindeki dosyalara erişim izniniz yok. Erişebildiğiniz başka bir klasör seçin."
                : "Klasör veya dosya bilgileri okunamadı. Klasör kaldırılmış, bağlantısı kesilmiş veya bir dosya listeleme sırasında değişmiş olabilir. Tekrar deneyin.";
            MessageBox.Show(this, message, "Klasör okunamadı", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            if (!IsDisposed && !Disposing)
            {
                selectFolderButton.Enabled = true;
                UseWaitCursor = false;
            }
        }
    }
}
