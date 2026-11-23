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
    private readonly FileMoveService moveService;
    private readonly Func<string, bool> confirmMove;
    private readonly Func<Task> beforeManualOperation;
    private bool openingHistory;
    private readonly Button generateButton;
    private readonly Button moveButton;
    private readonly Button stopButton;
    private readonly Button historyButton;
    private readonly DataGridView resultGrid;
    private readonly Label resultLabel;
    private readonly EspressoDetailsBox resultDetails;
    private readonly EspressoTabControl resultTabs;
    private readonly TabPage moveResultsTab;
    private string resultSortProperty = nameof(PreviewItem.FileName);
    private bool resultSortDescending;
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
    private string? ruleFingerprint;
    private FileMoveResult? lastMoveResult;
    private CancellationTokenSource? moveCancellation;
    public bool IsMoving { get; private set; }
    public event EventHandler? MovementStateChanged;
    public event EventHandler? MoveCompleted;

    public bool IsStale { get; private set; } = true;

    public PreviewControl(IRuleRepository repository, FileMoveService? moveService = null, Func<string, bool>? confirmMove = null,
        Func<Task>? beforeManualOperation = null)
    {
        this.repository = repository;
        this.moveService = moveService ?? new FileMoveService();
        this.beforeManualOperation = beforeManualOperation ?? (() => { FileOperationCoordinator.Shared.StopAutomatic(); return Task.CompletedTask; });
        this.confirmMove = confirmMove ?? (message => MessageBox.Show(this, message, "Dosyaları taşımayı onayla",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
        BackColor = EspressoTheme.Background;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sourceLabel = new Label { Text = "Kaynak: Dosyalar sekmesinden bir klasör seçin.", AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12) };
        generateButton = new EspressoButton
        {
            Text = "Önizlemeyi oluştur", AutoSize = true,
            FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 0, 12)
        };
        generateButton.FlatAppearance.BorderSize = 0;
        generateButton.Click += async (_, _) => await GeneratePreviewAsync();
        moveButton = new EspressoButton
        {
            Text = "Dosyaları taşı", AutoSize = true, Enabled = false,
            Margin = new Padding(10, 0, 0, 12)
        };
        moveButton.Click += async (_, _) => await MoveFilesAsync();
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        stopButton = new EspressoButton { Text = "Kalanları durdur", AutoSize = true, Enabled = false, Margin = new Padding(10, 0, 0, 12) };
        actions.Controls.AddRange([generateButton, moveButton, stopButton]);
        stateLabel = new Label
        {
            Text = "Önizleme oluşturulmadı. Taşıma yalnızca Dosyaları taşı düğmesi ve açık onayla başlatılır.",
            AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12)
        };
        stopButton.Click += (_, _) =>
        {
            moveCancellation?.Cancel();
            stopButton.Enabled = false;
            if (IsMoving) stateLabel.Text = "Durdurma istendi. Tamamlanan veya o anda tamamlanmakta olan taşıma geri alınmaz; sonuçları bekleyin.";
        };
        grid = new DataGridView
        {
            Dock = DockStyle.Fill, AutoGenerateColumns = false, ReadOnly = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            AllowUserToResizeColumns = true, RowHeadersVisible = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BorderStyle = BorderStyle.None,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            EnableHeadersVisualStyles = false, ColumnHeadersHeight = 38,
            AccessibleName = "Salt okunur kural önizlemesi"
        };
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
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
            if (item.Status == PreviewStatus.Conflict) e.CellStyle!.ForeColor = EspressoTheme.Error;
        };
        summaryLabel = new Label { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0), Text = "Henüz sonuç yok." };
        layout.Controls.Add(EspressoLayout.Header("Önizleme", "Planı incele. Dosyalar yalnızca açık onayınla taşınır."), 0, 0);
        var actionCard = new EspressoCard { Dock = DockStyle.Top, AutoSize = true };
        var actionLayout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2 };
        actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actionLayout.Controls.Add(sourceLabel, 0, 0);
        actionLayout.Controls.Add(actions, 0, 1);
        actionCard.Controls.Add(actionLayout);
        layout.Controls.Add(actionCard, 0, 1);
        layout.Controls.Add(stateLabel, 0, 3);
        resultGrid = new DataGridView
        {
            Dock = DockStyle.Fill, AutoGenerateColumns = false, ReadOnly = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            AllowUserToResizeColumns = true, RowHeadersVisible = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            AccessibleName = "Son tamamlanan taşımanın sonuçları"
        };
        foreach (DataGridViewColumn column in grid.Columns)
            resultGrid.Columns.Add((DataGridViewColumn)column.Clone());
        resultGrid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.ColumnIndex < 0 || e.Button != MouseButtons.Left) return;
            string property = resultGrid.Columns[e.ColumnIndex].DataPropertyName;
            resultSortDescending = property == resultSortProperty && !resultSortDescending;
            resultSortProperty = property;
            BindMoveResults();
        };
        resultLabel = new Label { AutoSize = true, Dock = DockStyle.Fill, Text = "Henüz tamamlanan taşıma yok.", Margin = new Padding(0, 0, 0, 8) };
        resultDetails = new EspressoDetailsBox
        {
            Dock = DockStyle.Fill,
            AccessibleName = "Seçilen dosyanın tam işlem ve hata açıklaması",
            Text = "Ayrıntısını görmek için bir işlem sonucu seçin.",
            Margin = new Padding(0, 8, 0, 0)
        };
        resultGrid.SelectionChanged += (_, _) =>
        {
            if (resultGrid.SelectedRows.Count > 0 && resultGrid.SelectedRows[0].DataBoundItem is FileMoveItem item)
                ShowMoveDetails(item);
        };
        var resultLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        resultLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        resultLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        resultLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        resultLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
        resultLayout.Controls.Add(resultLabel, 0, 0);
        resultLayout.Controls.Add(resultGrid, 0, 1);
        resultLayout.Controls.Add(resultDetails, 0, 2);
        historyButton = new EspressoButton { Text = "İşlem geçmişi / Geri al", AutoSize = true };
        historyButton.Click += async (_, _) =>
        {
            if (IsMoving || openingHistory) return;
            openingHistory = true;
            IsMoving = true; UpdateActionState(); MovementStateChanged?.Invoke(this, EventArgs.Empty);
            try
            {
                await this.beforeManualOperation();
                IsMoving = false;
                using var historyForm = new FileHistoryForm(this.moveService.History,
                    value => { IsMoving = value; UpdateActionState(); MovementStateChanged?.Invoke(this, EventArgs.Empty); },
                    () => { InvalidatePreview("Geri alma işlemi denendi; dosya konumları değişmiş olabilir."); MoveCompleted?.Invoke(this, EventArgs.Empty); });
                historyForm.ShowDialog(this);
            }
            finally
            {
                openingHistory = false; IsMoving = false; UpdateActionState();
                MovementStateChanged?.Invoke(this, EventArgs.Empty);
            }
        };
        var resultsShell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        resultsShell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        resultsShell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        resultsShell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        resultsShell.Controls.Add(historyButton, 0, 0);
        resultsShell.Controls.Add(resultLayout, 0, 1);
        resultTabs = new EspressoTabControl { Dock = DockStyle.Fill };
        var planTab = new TabPage("Önizleme planı");
        planTab.Controls.Add(grid);
        moveResultsTab = new TabPage("Son taşıma sonuçları");
        moveResultsTab.Controls.Add(resultsShell);
        resultTabs.TabPages.AddRange([planTab, moveResultsTab]);
        var tableCard = new EspressoCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 14) };
        tableCard.Controls.Add(resultTabs.CreateHost());
        layout.Controls.Add(tableCard, 0, 2);
        layout.Controls.Add(summaryLabel, 0, 4);
        Controls.Add(layout);
        EspressoTheme.Apply(this);
        EspressoTheme.StyleButton(moveButton, primary: true);
        sourceLabel.ForeColor = summaryLabel.ForeColor = EspressoTheme.Muted;
    }

    internal async Task InspectHistoryAsync()
    {
        int inspectedVersion = version;
        try
        {
            int pending = await Task.Run(() =>
            {
                using var session = moveService.History.Open();
                int count = session.Entries.Count(e => e.State is FileHistoryState.MovePending or FileHistoryState.UndoPending);
                new FileHistoryRecoveryService().Inspect(session);
                return count;
            });
            if (IsDisposed || Disposing || IsMoving || inspectedVersion != version || lastMoveResult is not null) return;
            if (pending > 0) resultLabel.Text = "Yarım işlem kayıtları değerlendirildi. İşlem geçmişi / Geri al düğmesinden sonuçlarını kontrol edin. Hiçbir dosya otomatik taşınmadı.";
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        {
            if (IsDisposed || Disposing) return;
            if (IsMoving || inspectedVersion != version || lastMoveResult is not null) return;
            resultLabel.Text = "Geçmiş okunamadı; mevcut geçmiş korunuyor. Taşıma/geri alma geçmiş doğrulanmadan çalışmaz. " + ex.Message;
            resultLabel.ForeColor = EspressoTheme.Error;
            if (!IsMoving) stateLabel.Text = "Geçmiş hatası: Son taşıma sonuçları bölümündeki açıklamayı kontrol edin.";
        }
    }

    private void AddColumn(string property, string title, int width) => grid.Columns.Add(new DataGridViewTextBoxColumn
    {
        DataPropertyName = property, HeaderText = title, Width = width, MinimumWidth = 80,
        SortMode = DataGridViewColumnSortMode.Programmatic
    });

    public void SetSource(string folder, ScanOptions options)
    {
        if (string.Equals(sourceFolder, folder, StringComparison.Ordinal) && scanOptions == options) return;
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
        moveCancellation?.Cancel();
        IsStale = true;
        ruleFingerprint = null;
        items = [];
        grid.DataSource = null;
        summaryLabel.Text = "Güncel sonuç yok.";
        stateLabel.Text = "Önizleme güncel değil. " + reason + " Önizlemeyi yeniden oluşturun.";
        stateLabel.ForeColor = EspressoTheme.Warning;
        UpdateActionState();
    }

    private async Task GeneratePreviewAsync()
    {
        if (IsMoving) return;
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
            var calculation = await Task.Run(() =>
            {
                var rules = repository.Load();
                return (Result: previewService.Create(folder, options, rules, cancellation.Token), Fingerprint: Fingerprint(rules));
            });
            if (IsDisposed || Disposing || requestedVersion != version) return;
            var result = calculation.Result;
            items = result.Items.ToList();
            BindItems();
            IsStale = false;
            ruleFingerprint = calculation.Fingerprint;
            UpdateActionState();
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
            stateLabel.ForeColor = EspressoTheme.Error;
        }
        finally { if (ReferenceEquals(previewCancellation, cancellation)) previewCancellation = null; }
    }

    private void Grid_ColumnHeaderMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (IsMoving) return;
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
        UpdateSortTitles();
    }

    private void UpdateSortTitles()
    {
        foreach (DataGridViewColumn column in grid.Columns)
        {
            string title = column.HeaderText.TrimEnd(' ', '▲', '▼');
            column.HeaderText = column.DataPropertyName == sortProperty ? $"{title}  {(sortDescending ? "▼" : "▲")}" : title;
        }
    }

    private void BindMoveResults()
    {
        if (lastMoveResult is null) return;
        Func<FileMoveItem, string> key = resultSortProperty switch
        {
            nameof(PreviewItem.CurrentLocation) => i => i.CurrentLocation,
            nameof(PreviewItem.RuleName) => i => i.RuleName,
            nameof(PreviewItem.TargetFolder) => i => i.TargetFolder,
            nameof(PreviewItem.StatusText) => i => i.StatusText,
            nameof(PreviewItem.Detail) => i => i.Detail,
            _ => i => i.FileName
        };
        var ordered = resultSortDescending ? lastMoveResult.Items.OrderByDescending(key, StringComparer.CurrentCultureIgnoreCase)
            : lastMoveResult.Items.OrderBy(key, StringComparer.CurrentCultureIgnoreCase);
        resultGrid.DataSource = ordered.ThenBy(i => i.Plan.SourcePath, StringComparer.CurrentCultureIgnoreCase).ToList();
        resultGrid.ClearSelection();
        resultGrid.CurrentCell = null;
        // Başarısız dosyanın açıklaması en sağdaki sütun görünmese de ilk anda okunabilsin.
        var firstDetail = lastMoveResult.Items.FirstOrDefault(i => i.Status == FileMoveStatus.Failed)
            ?? lastMoveResult.Items.FirstOrDefault();
        if (firstDetail is not null) ShowMoveDetails(firstDetail);
        else resultDetails.Text = "Gösterilecek işlem sonucu yok.";
        foreach (DataGridViewColumn column in resultGrid.Columns)
        {
            string title = column.HeaderText.TrimEnd(' ', '▲', '▼');
            column.HeaderText = column.DataPropertyName == resultSortProperty ? $"{title}  {(resultSortDescending ? "▼" : "▲")}" : title;
        }
    }

    private void ShowMoveDetails(FileMoveItem item)
    {
        resultDetails.Text = $"Dosya: {item.FileName} • Durum: {item.StatusText}\r\n"
            + $"Kaynak: {item.Plan.SourcePath}\r\nHedef: {item.Plan.DestinationPath}\r\n"
            + item.Detail.Replace("\r\n", "\n").Replace("\n", "\r\n");
        resultDetails.ScrollToStart();
    }

    private void UpdateActionState()
    {
        generateButton.Enabled = !IsMoving;
        historyButton.Enabled = !IsMoving;
        stopButton.Enabled = IsMoving && moveCancellation is { IsCancellationRequested: false };
        moveButton.Enabled = !IsMoving && !IsStale && items.Any(i => i.Status == PreviewStatus.Planned)
            && items.Where(i => i.Status == PreviewStatus.Planned).All(i => i.SourceSnapshot?.Identity is not null);
    }

    private static string Fingerprint(IEnumerable<OrganizationRule> rules)
        => JsonSerializer.Serialize(rules.Select(RuleValues.Normalize).ToArray());

    private async Task MoveFilesAsync()
    {
        if (IsMoving || IsStale || !moveButton.Enabled) return;
        int approvedVersion = version;
        var approvedItems = items.ToArray();
        string approvedSource = sourceFolder;
        string? approvedRules = ruleFingerprint;
        bool started = false;
        using var cancellation = new CancellationTokenSource();
        IsMoving = true;
        UpdateActionState();
        try
        {
            MovementStateChanged?.Invoke(this, EventArgs.Empty);
            await beforeManualOperation();
            if (IsDisposed || Disposing || approvedVersion != version || IsStale) return;
            // UI dışında düzenlenmiş JSON da onay öncesinde kontrol edilir.
            string currentRules = await Task.Run(() => Fingerprint(repository.Load()));
            if (IsDisposed || Disposing || approvedVersion != version || IsStale) return;
            if (currentRules != approvedRules)
            {
                InvalidatePreview("Kayıtlı kurallar değişmiş.");
                return;
            }
            int planned = approvedItems.Count(i => i.Status == PreviewStatus.Planned);
            int conflicts = approvedItems.Count(i => i.Status == PreviewStatus.Conflict);
            int otherSkipped = approvedItems.Length - planned - conflicts;
            if (!confirmMove($"Taşınması planlanan: {planned:N0}\nÇakışmalı (taşınmayacak): {conflicts:N0}\nDiğer atlanacak: {otherSkipped:N0}\n\n"
                + "Dosyalar yeniden doğrulanacak; değişen veya güvenli bulunmayan dosyalar taşınmayacak.\n"
                + "Yalnızca aynı yerel sabit NTFS hacmi desteklenir. Geri alma yalnızca geçmişi ve dosyası doğrulanabilen taşımalarda mümkündür.\n\nDosyaları gerçekten taşımak istiyor musunuz?")) return;
            if (IsDisposed || Disposing || approvedVersion != version || IsStale) return;

            string confirmedRules = await Task.Run(() => Fingerprint(repository.Load()));
            if (IsDisposed || Disposing || approvedVersion != version || IsStale) return;
            if (confirmedRules != approvedRules)
            {
                InvalidatePreview("Onay penceresi açıkken kayıtlı kurallar değişmiş.");
                return;
            }

            moveCancellation = cancellation;
            UpdateActionState();
            IsStale = true; // Aynı onaylı plan ikinci kez yürütülemez.
            started = true;
            stateLabel.Text = "Dosyalar doğrulanıyor ve taşınıyor… Lütfen işlemin bitmesini bekleyin.";
            var request = new FileMoveRequest(approvedSource, approvedItems, IsPreviewCurrent: true, IsConfirmed: true);
            var result = await Task.Run(() => moveService.Execute(request, cancellation.Token));
            if (IsDisposed || Disposing) return;
            // Tamamlanan gerçek işlemler, önizleme değişse bile kendi bağlamında görünür kalır.
            lastMoveResult = result;
            BindMoveResults();
            string counts = $"Taşınan: {result.MovedCount:N0} • Atlanan: {result.SkippedCount:N0} • Başarısız: {result.FailedCount:N0}";
            bool sameVersion = approvedVersion == version;
            resultLabel.Text = $"Kaynak: {approvedSource}\nOnaylanan önizleme sürümü: {approvedVersion} • "
                + (result.WasCancelled ? "Durdurma istendi; tamamlanan taşıma geri alınmadı. " : "İşlem tamamlandı. ")
                + counts + (sameVersion ? "" : "\nBu sonuçlar önceki plana aittir; mevcut önizleme durumunu değiştirmez.");
            moveResultsTab.Text = "Son taşıma sonuçları";
            if (sameVersion)
            {
                items = [];
                grid.DataSource = null;
                resultTabs.SelectedTab = moveResultsTab;
                stateLabel.Text = result.WasCancelled
                    ? "Durdurma tamamlandı. Gerçek işlem sonuçlarını kontrol edin; taşınan dosyalar geri alınmadı."
                    : "Taşıma tamamlandı. Sonuçlar ayrı sekmede; yeni taşıma için yeniden önizleme oluşturun.";
                stateLabel.ForeColor = result.FailedCount > 0 ? EspressoTheme.Error : ForeColor;
                summaryLabel.Text = counts;
            }
            else moveResultsTab.Text = "Son taşıma sonuçları (önceki plan)";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException or ArgumentException or NotSupportedException)
        {
            if (IsDisposed || Disposing) return;
            string message = (started ? "Bazı dosyalar taşınmış olabilir. Kaynak ve hedefleri kontrol edip yeniden önizleme oluşturun. "
                : "Taşıma başlatılmadı. Kuralları ve erişim izinlerini kontrol edin. ") + ex.Message;
            if (approvedVersion == version)
            {
                InvalidatePreview("Taşıma hazırlığı veya sonuç işlemesi tamamlanamadı.");
                stateLabel.Text = message;
                stateLabel.ForeColor = EspressoTheme.Error;
            }
            if (started)
            {
                resultLabel.Text = $"Son girişim: {approvedSource}\nÖnizleme sürümü: {approvedVersion}\n" + message
                    + "\nAşağıdaki önceki sonuçlar bu girişime ait değildir.\n\n" + resultLabel.Text;
                moveResultsTab.Text = "Taşıma sonuçları / son girişimde hata";
            }
        }
        finally
        {
            moveCancellation = null;
            IsMoving = false;
            if (started && approvedVersion == version) { IsStale = true; ruleFingerprint = null; }
            if (!IsDisposed && !Disposing)
            {
                UpdateActionState();
                MovementStateChanged?.Invoke(this, EventArgs.Empty);
                if (started) MoveCompleted?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) previewCancellation?.Cancel();
        if (disposing) moveCancellation?.Cancel();
        base.Dispose(disposing);
    }
}
