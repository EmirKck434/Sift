using Sift.Models;

namespace Sift.Forms;

partial class MainForm
{
    private Button selectFolderButton = null!;
    private TextBox folderPathTextBox = null!;
    private DataGridView filesGrid = null!;
    private Label statusLabel = null!;
    private CheckBox showHiddenCheckBox = null!;
    private CheckBox includeSubfoldersCheckBox = null!;
    private PreviewControl previewControl = null!;

    private void InitializeComponent()
    {
        SuspendLayout();
        Text = "Sift";
        ClientSize = new Size(1040, 680);
        MinimumSize = new Size(760, 500);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 10F);
        BackColor = Color.FromArgb(245, 247, 250);
        ForeColor = Color.FromArgb(30, 41, 59);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(24),
            ColumnCount = 1,
            RowCount = 6
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));

        layout.Controls.Add(new Label
        {
            Text = "Sift", Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 24F, FontStyle.Bold)
        }, 0, 0);
        layout.Controls.Add(new Label
        {
            Text = "Dosyalarınıza düzen getirin. Başlamak için bir klasör seçin.",
            Dock = DockStyle.Fill, ForeColor = Color.FromArgb(71, 85, 105)
        }, 0, 1);

        var folderLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        folderLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        folderPathTextBox = new TextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true,
            PlaceholderText = "Henüz klasör seçilmedi", AccessibleName = "Seçilen klasör",
            Margin = new Padding(0, 9, 12, 0)
        };
        selectFolderButton = new Button
        {
            Text = "Klasör seç…", Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(37, 99, 235), ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 3, 0, 9),
            Cursor = Cursors.Hand
        };
        selectFolderButton.FlatAppearance.BorderSize = 0;
        selectFolderButton.Click += SelectFolderButton_Click;
        folderLayout.Controls.Add(folderPathTextBox, 0, 0);
        folderLayout.Controls.Add(selectFolderButton, 1, 0);
        layout.Controls.Add(folderLayout, 0, 2);

        var optionsPanel = new FlowLayoutPanel { Dock = DockStyle.Fill };
        showHiddenCheckBox = new CheckBox { Text = "Gizli ve sistem dosyalarını göster", AutoSize = true };
        includeSubfoldersCheckBox = new CheckBox { Text = "Alt klasörleri tara", AutoSize = true };
        showHiddenCheckBox.CheckedChanged += ScanOptions_Changed;
        includeSubfoldersCheckBox.CheckedChanged += ScanOptions_Changed;
        optionsPanel.Controls.Add(showHiddenCheckBox);
        optionsPanel.Controls.Add(includeSubfoldersCheckBox);
        layout.Controls.Add(optionsPanel, 0, 3);

        filesGrid = new DataGridView
        {
            Dock = DockStyle.Fill, AutoGenerateColumns = false,
            ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, RowHeadersVisible = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            GridColor = Color.FromArgb(226, 232, 240),
            EnableHeadersVisualStyles = false, ColumnHeadersHeight = 38,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            AccessibleName = "Seçilen klasördeki dosyalar"
        };
        filesGrid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(226, 232, 240);
        filesGrid.ColumnHeadersDefaultCellStyle.ForeColor = ForeColor;
        filesGrid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        filesGrid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(219, 234, 254);
        filesGrid.DefaultCellStyle.SelectionForeColor = ForeColor;
        filesGrid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
        filesGrid.RowTemplate.Height = 32;
        filesGrid.DataBindingComplete += (_, _) => { filesGrid.ClearSelection(); filesGrid.CurrentCell = null; };
        filesGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            DataPropertyName = nameof(FileItem.Location), HeaderText = "Konum", FillWeight = 35, MinimumWidth = 120
        });
        filesGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            DataPropertyName = nameof(FileItem.Name), HeaderText = "Dosya adı", FillWeight = 45, MinimumWidth = 130
        });
        filesGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            DataPropertyName = nameof(FileItem.Extension), HeaderText = "Uzantı", FillWeight = 12, MinimumWidth = 90
        });
        filesGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            DataPropertyName = nameof(FileItem.DisplaySize), HeaderText = "Boyut", FillWeight = 16, MinimumWidth = 90
        });
        filesGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            DataPropertyName = nameof(FileItem.LastModified), HeaderText = "Son değiştirilme tarihi",
            FillWeight = 27, MinimumWidth = 200, DefaultCellStyle = new DataGridViewCellStyle { Format = "dd.MM.yyyy HH:mm" }
        });
        filesGrid.ColumnHeaderMouseClick += FilesGrid_ColumnHeaderMouseClick;
        foreach (DataGridViewColumn column in filesGrid.Columns)
            column.SortMode = DataGridViewColumnSortMode.Programmatic;
        layout.Controls.Add(filesGrid, 0, 4);

        statusLabel = new Label
        {
            Text = "Hazır • Bir klasör seçin. Dosyalarınızda değişiklik yapılmaz.",
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(71, 85, 105)
        };
        layout.Controls.Add(statusLabel, 0, 5);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.Selecting += (_, e) =>
        {
            // TabPage.Enabled sekme seçimini engellemez (fare, klavye ve programatik seçim).
            if (previewControl is not null && previewControl.IsMoving) e.Cancel = true;
        };
        var filesTab = new TabPage("Dosyalar");
        filesTab.Controls.Add(layout);
        var rulesTab = new TabPage("Kurallar");
        var rulesControl = new RulesControl(ruleRepository) { Dock = DockStyle.Fill };
        rulesTab.Controls.Add(rulesControl);
        var previewTab = new TabPage("Önizleme");
        previewControl = new PreviewControl(ruleRepository) { Dock = DockStyle.Fill };
        previewTab.Controls.Add(previewControl);
        previewControl.MovementStateChanged += (_, _) =>
        {
            filesTab.Enabled = !previewControl.IsMoving;
            rulesTab.Enabled = !previewControl.IsMoving;
        };
        previewControl.MoveCompleted += async (_, _) => await RefreshFilesAsync();
        rulesControl.RulesChanged += (_, _) => previewControl.InvalidatePreview("Kurallar veya kural öncelikleri değişti/yeniden yüklendi.");
        folderPathTextBox.TextChanged += (_, _) => UpdatePreviewSource();
        tabs.TabPages.Add(filesTab);
        tabs.TabPages.Add(rulesTab);
        tabs.TabPages.Add(previewTab);
        Controls.Add(tabs);
        ResumeLayout(false);
    }
}
