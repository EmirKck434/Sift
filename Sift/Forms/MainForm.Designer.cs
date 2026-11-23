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
    private AutoOrganizeControl automaticControl = null!;

    private void InitializeComponent()
    {
        SuspendLayout();
        Text = "Sift";
        ClientSize = new Size(1040, 680);
        MinimumSize = new Size(760, 500);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 10F);
        BackColor = EspressoTheme.Background;
        ForeColor = EspressoTheme.Text;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 3
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(EspressoLayout.Header("Dosyalar", "Dosyalarını tek yerden yönet."), 0, 0);

        var folderCard = new EspressoCard { Dock = DockStyle.Top, AutoSize = true };
        var folderLayout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 3 };
        folderLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        folderLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        folderLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        folderLayout.Controls.Add(new Label { Text = "Seçili klasör", AutoSize = true, ForeColor = EspressoTheme.Muted, Margin = new Padding(0, 0, 0, 12) }, 0, 0);
        var pathRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 12) };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var folderGlyph = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        folderGlyph.Paint += (_, e) => EspressoLayout.DrawGlyph(e.Graphics,
            new Rectangle(0, 0, folderGlyph.LogicalToDeviceUnits(20), folderGlyph.LogicalToDeviceUnits(20)), "folder", EspressoTheme.Copper);
        folderPathTextBox = new TextBox
        {
            Dock = DockStyle.Top, ReadOnly = true,
            PlaceholderText = "Henüz klasör seçilmedi", AccessibleName = "Seçilen klasör",
            Margin = Padding.Empty
        };
        pathRow.Controls.Add(folderGlyph, 0, 0);
        var pathHost = new Panel { Dock = DockStyle.Top, Height = folderPathTextBox.PreferredHeight, Margin = Padding.Empty };
        var pathPlaceholder = new Label { Text = "Henüz klasör seçilmedi", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
        pathHost.Controls.Add(folderPathTextBox);
        pathHost.Controls.Add(pathPlaceholder);
        pathPlaceholder.BringToFront();
        folderPathTextBox.TextChanged += (_, _) => pathPlaceholder.Visible = folderPathTextBox.TextLength == 0;
        pathRow.Controls.Add(pathHost, 1, 0);
        folderLayout.Controls.Add(pathRow, 0, 1);
        selectFolderButton = new EspressoButton
        {
            Text = "Klasör seç", Dock = DockStyle.Fill, Margin = Padding.Empty
        };
        selectFolderButton.Click += SelectFolderButton_Click;
        folderLayout.Controls.Add(selectFolderButton, 0, 2);
        folderCard.Controls.Add(folderLayout);
        layout.Controls.Add(folderCard, 0, 1);

        var listCard = new EspressoCard { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var listLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        listLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        listLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        listLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        listLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        listLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        listLayout.Controls.Add(new Label { Text = "Dosya listesi", AutoSize = true, Margin = new Padding(0, 0, 0, 12) }, 0, 0);
        var optionsPanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
        showHiddenCheckBox = new EspressoCheckBox { Text = "Gizli ve sistem dosyalarını göster", AutoSize = true };
        includeSubfoldersCheckBox = new EspressoCheckBox { Text = "Alt klasörleri tara", AutoSize = true };
        showHiddenCheckBox.CheckedChanged += ScanOptions_Changed;
        includeSubfoldersCheckBox.CheckedChanged += ScanOptions_Changed;
        optionsPanel.Controls.AddRange([showHiddenCheckBox, includeSubfoldersCheckBox]);
        listLayout.Controls.Add(optionsPanel, 0, 1);

        filesGrid = new DataGridView
        {
            Dock = DockStyle.Fill, AutoGenerateColumns = false,
            ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, RowHeadersVisible = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            EnableHeadersVisualStyles = false, ColumnHeadersHeight = 38,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            AccessibleName = "Seçilen klasördeki dosyalar"
        };
        filesGrid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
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
        var gridHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var emptyState = new Label
        {
            Text = "Gösterilecek dosya yok. Bir klasör seçin veya tarama seçeneklerini kontrol edin.",
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = EspressoTheme.Muted,
            Padding = new Padding(16)
        };
        gridHost.Controls.Add(filesGrid);
        gridHost.Controls.Add(emptyState);
        emptyState.BringToFront();
        filesGrid.DataBindingComplete += (_, _) => emptyState.Visible = filesGrid.Rows.Count == 0;
        filesGrid.DataSourceChanged += (_, _) => emptyState.Visible = filesGrid.DataSource is null;
        listLayout.Controls.Add(gridHost, 0, 2);

        statusLabel = new Label
        {
            Text = "Hazır • Bir klasör seçin. Dosyalarınızda değişiklik yapılmaz.",
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = EspressoTheme.Muted
        };
        statusLabel.AutoSize = true;
        statusLabel.Margin = new Padding(0, 12, 0, 0);
        listLayout.Controls.Add(statusLabel, 0, 3);
        listCard.Controls.Add(listLayout);
        layout.Controls.Add(listCard, 0, 2);
        var tabs = new EspressoTabControl { Dock = DockStyle.Fill };
        tabs.Selecting += (_, e) =>
        {
            // TabPage.Enabled sekme seçimini engellemez (fare, klavye ve programatik seçim).
            if ((previewControl is not null && previewControl.IsMoving)
                || (automaticControl is not null && automaticControl.IsMovingFile)) e.Cancel = true;
        };
        var filesTab = new TabPage("Dosyalar");
        filesTab.Controls.Add(layout);
        var rulesTab = new TabPage("Kurallar");
        var rulesControl = new RulesControl(ruleRepository) { Dock = DockStyle.Fill };
        rulesTab.Controls.Add(rulesControl);
        var previewTab = new TabPage("Önizleme");
        automaticControl = new AutoOrganizeControl(ruleRepository, historyRepository);
        previewControl = new PreviewControl(ruleRepository, new Sift.Services.FileMoveService(history: historyRepository),
            beforeManualOperation: () => automaticControl.StopAsync("Manuel taşıma veya Undo için otomatik izleme durduruldu.")) { Dock = DockStyle.Fill };
        previewTab.Controls.Add(previewControl);
        previewControl.MovementStateChanged += (_, _) =>
        {
            filesTab.Enabled = !previewControl.IsMoving && !automaticControl.IsMovingFile;
            rulesTab.Enabled = !previewControl.IsMoving && !automaticControl.IsMovingFile;
            tabs.Invalidate();
        };
        previewControl.MoveCompleted += async (_, _) => await RefreshFilesAsync();
        rulesControl.RulesChanged += (_, _) =>
        {
            automaticControl.StopForRuleChange();
            previewControl.InvalidatePreview("Kurallar veya kural öncelikleri değişti/yeniden yüklendi.");
        };
        automaticControl.StateChanged += (_, _) =>
        {
            filesTab.Enabled = !previewControl.IsMoving && !automaticControl.IsMovingFile;
            rulesTab.Enabled = !previewControl.IsMoving && !automaticControl.IsMovingFile;
            tabs.Invalidate();
        };
        automaticControl.FilesMoved += async (_, _) =>
        {
            previewControl.InvalidatePreview("Otomatik taşıma yapıldı; dosya konumları değişti.");
            await RefreshFilesAsync();
        };
        folderPathTextBox.TextChanged += (_, _) => UpdatePreviewSource();
        tabs.TabPages.Add(filesTab);
        tabs.TabPages.Add(rulesTab);
        tabs.TabPages.Add(previewTab);
        var automaticTab = new TabPage("Otomatik Düzenleme");
        automaticTab.Controls.Add(automaticControl);
        tabs.TabPages.Add(automaticTab);
        Controls.Add(tabs.CreateHost(sidebar: true));
        EspressoTheme.Apply(this);
        EspressoTheme.StyleButton(selectFolderButton, primary: true);
        statusLabel.ForeColor = EspressoTheme.Muted;
        folderPathTextBox.BorderStyle = BorderStyle.None;
        ResumeLayout(false);
    }
}
