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
    private FileHistoryForm? historyWindow;
    private bool closing;
    private int historyReads;
    private int previewJobs;
    public bool HasUiOperation => IsMoving || openingHistory || historyReads > 0 || previewJobs > 0;
    public void RequestShutdown(bool systemShutdown = false)
    {
        closing = true; previewCancellation?.Cancel(); moveCancellation?.Cancel();
        historyWindow?.RequestShutdown(systemShutdown); UpdateActionState();
    }
    public async Task WaitForIdleAsync()
    {
        if (historyWindow is { IsDisposed: false } history)
        { await history.WaitForIdleAsync(); history.Close(); }
        while (HasUiOperation) await Task.Delay(40);
    }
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
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<bool> CanBeginMove { get; set; } = () => true;
    public void RefreshRuleCommandAvailability() { if (!IsDisposed && !Disposing) UpdateActionState(); }

    public bool IsStale { get; private set; } = true;

    public PreviewControl(IRuleRepository repository, FileMoveService? moveService = null, Func<string, bool>? confirmMove = null,
        Func<Task>? beforeManualOperation = null)
    {
        this.repository = repository;
        this.moveService = moveService ?? new FileMoveService();
        this.beforeManualOperation = beforeManualOperation ?? (() => { FileOperationCoordinator.Shared.StopAutomatic(); return Task.CompletedTask; });
        this.confirmMove = confirmMove ?? (message => Sift.Forms.AppDialog.Show(this, message, "Confirm File Move",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
        BackColor = EspressoTheme.Background;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sourceLabel = new Label { Text = "Source: Choose a folder in Files.", AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12) };
        generateButton = new EspressoButton
        {
            Text = UiText.GeneratePreview, AutoSize = true,
            FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 0, 12)
        };
        generateButton.FlatAppearance.BorderSize = 0;
        generateButton.Click += async (_, _) => await GeneratePreviewAsync();
        moveButton = new EspressoButton
        {
            Text = UiText.MoveFiles, AutoSize = true, Enabled = false,
            Margin = new Padding(10, 0, 0, 12)
        };
        moveButton.Click += async (_, _) => await MoveFilesAsync();
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        stopButton = new EspressoButton { Text = UiText.StopRemaining, AutoSize = true, Enabled = false, Margin = new Padding(10, 0, 0, 12) };
        actions.Controls.AddRange([generateButton, moveButton, stopButton]);
        stateLabel = new Label
        {
            Text = "No preview yet. Files move only after you select Move Files and confirm.",
            AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12)
        };
        stopButton.Click += (_, _) =>
        {
            moveCancellation?.Cancel();
            stopButton.Enabled = false;
            if (IsMoving) stateLabel.Text = "Stop requested. Completed moves and a move already in progress cannot be cancelled. Please wait for the results.";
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
            AccessibleName = "Read-only rule preview"
        };
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.RowTemplate.Height = 32;
        AddColumn(nameof(PreviewItem.FileName), UiText.FileName, 170);
        AddColumn(nameof(PreviewItem.CurrentLocation), "Current Location", 240);
        AddColumn(nameof(PreviewItem.RuleName), "Matched Rule", 170);
        AddColumn(nameof(PreviewItem.TargetFolder), UiText.DestinationFolder, 240);
        AddColumn(nameof(PreviewItem.StatusText), UiText.Status, 215);
        AddColumn(nameof(PreviewItem.Detail), UiText.Details, 400);
        grid.ColumnHeaderMouseClick += Grid_ColumnHeaderMouseClick;
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not PreviewItem item) return;
            if (item.Status == PreviewStatus.Conflict) e.CellStyle!.ForeColor = EspressoTheme.Error;
        };
        summaryLabel = new Label { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0), Text = "No results yet." };
        layout.Controls.Add(EspressoLayout.Header(UiText.Preview, "Review the plan. Files move only after you confirm."), 0, 0);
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
            AccessibleName = "Results of the last completed move"
        };
        foreach (DataGridViewColumn column in grid.Columns)
            resultGrid.Columns.Add((DataGridViewColumn)column.Clone());
        resultGrid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || resultGrid.Rows[e.RowIndex].DataBoundItem is not FileMoveItem item) return;
            if (item.IsCompletionIncomplete) e.CellStyle!.ForeColor = EspressoTheme.Warning;
            else if (item.Status == FileMoveStatus.Failed) e.CellStyle!.ForeColor = EspressoTheme.Error;
        };
        resultGrid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.ColumnIndex < 0 || e.Button != MouseButtons.Left) return;
            string property = resultGrid.Columns[e.ColumnIndex].DataPropertyName;
            resultSortDescending = property == resultSortProperty && !resultSortDescending;
            resultSortProperty = property;
            BindMoveResults();
        };
        resultLabel = new Label { AutoSize = true, Dock = DockStyle.Fill, Text = "No completed moves yet.", Margin = new Padding(0, 0, 0, 8) };
        resultDetails = new EspressoDetailsBox
        {
            Dock = DockStyle.Fill,
            AccessibleName = "Full operation and error details for the selected file",
            Text = "Select a result to view its details.",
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
        historyButton = new EspressoButton { Text = "History / Undo", AutoSize = true };
        historyButton.Click += async (_, _) =>
        {
            if (closing || IsMoving || openingHistory) return;
            openingHistory = true;
            IsMoving = true; UpdateActionState(); MovementStateChanged?.Invoke(this, EventArgs.Empty);
            try
            {
                await this.beforeManualOperation();
                if (closing) return;
                IsMoving = false;
                using var historyForm = new FileHistoryForm(this.moveService.History,
                    value => { IsMoving = value; UpdateActionState(); MovementStateChanged?.Invoke(this, EventArgs.Empty); },
                    () => { InvalidatePreview("Undo was attempted; file locations may have changed."); MoveCompleted?.Invoke(this, EventArgs.Empty); },
                    undo: new FileUndoService(this.moveService.History, coordinator: this.moveService.Coordinator));
                historyWindow = historyForm;
                historyForm.ShowDialog(FindForm());
            }
            finally
            {
                historyWindow = null; openingHistory = false; IsMoving = false; UpdateActionState();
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
        var planTab = new TabPage(UiText.PreviewPlan);
        planTab.Controls.Add(grid);
        moveResultsTab = new TabPage(UiText.LastMoveResults);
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
        if (closing) return;
        historyReads++;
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
            if (pending > 0) resultLabel.Text = "Interrupted operations have been reviewed. Select History / Undo to see the results. No files were moved automatically.";
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        {
            if (IsDisposed || Disposing) return;
            if (IsMoving || inspectedVersion != version || lastMoveResult is not null) return;
            resultLabel.Text = "Unable to read history. Existing data is preserved. Move and Undo are disabled until history can be verified. " + ex.Message;
            resultLabel.ForeColor = EspressoTheme.Error;
            if (!IsMoving) stateLabel.Text = "History error: Check the details in Last Move Results.";
        }
        finally { historyReads--; }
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
        sourceLabel.Text = string.IsNullOrWhiteSpace(folder) ? "Source: Choose a folder in Files."
            : $"Source: {folder}\nSubfolders: {(options.IncludeSubfolders ? "on" : "off")} • Hidden/system files: {(options.ShowHidden ? "shown" : "hidden")}";
        InvalidatePreview("The source folder or scan options have changed.");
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
        summaryLabel.Text = "No current results.";
        stateLabel.Text = "Preview is out of date. " + reason + " Generate a new preview.";
        stateLabel.ForeColor = EspressoTheme.Warning;
        UpdateActionState();
    }

    private async Task GeneratePreviewAsync()
    {
        if (closing || IsMoving) return;
        InvalidatePreview("A new preview was requested.");
        if (string.IsNullOrWhiteSpace(sourceFolder))
        {
            stateLabel.Text = "Choose a source folder in Files first.";
            return;
        }
        int requestedVersion = version;
        string folder = sourceFolder;
        var options = scanOptions;
        using var cancellation = new CancellationTokenSource();
        previewCancellation = cancellation;
        previewJobs++;
        stateLabel.Text = "Generating preview… Files are read only.";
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
                : "Preview ready • This is a snapshot; no files have moved. Generate it again if files have changed.";
            summaryLabel.Text = $"Scanned: {result.TotalCount:N0} • Matched: {result.MatchedCount:N0} • Conflicts: {result.ConflictCount:N0} • Unmatched: {result.UnmatchedCount:N0}\n"
                + $"Skipped: {result.SkippedCount:N0} • Unreadable items: {result.UnreadableItems:N0}";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException or ArgumentException or NotSupportedException)
        {
            if (IsDisposed || Disposing || requestedVersion != version) return;
            stateLabel.Text = ex is JsonException
                ? "Unable to load rules: the JSON is damaged or invalid. Check Rules."
                : "Unable to generate a preview. Check the source folder, rules and access permissions. " + ex.Message;
            stateLabel.ForeColor = EspressoTheme.Error;
        }
        finally { previewJobs--; if (ReferenceEquals(previewCancellation, cancellation)) previewCancellation = null; }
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
        var firstDetail = MoveResultPresenter.Create(lastMoveResult).AttentionItem;
        if (firstDetail is not null)
        {
            foreach (DataGridViewRow row in resultGrid.Rows)
            {
                if (!ReferenceEquals(row.DataBoundItem, firstDetail)) continue;
                resultGrid.CurrentCell = row.Cells[0];
                row.Selected = true;
                if (resultGrid.IsHandleCreated && resultGrid.Visible && !row.Displayed)
                    resultGrid.FirstDisplayedScrollingRowIndex = row.Index;
                break;
            }
            ShowMoveDetails(firstDetail);
        }
        else resultDetails.Text = "No operation results to display.";
        foreach (DataGridViewColumn column in resultGrid.Columns)
        {
            string title = column.HeaderText.TrimEnd(' ', '▲', '▼');
            column.HeaderText = column.DataPropertyName == resultSortProperty ? $"{title}  {(resultSortDescending ? "▼" : "▲")}" : title;
        }
    }

    private void ShowMoveDetails(FileMoveItem item)
    {
        resultDetails.Text = $"File: {item.FileName} • Status: {item.StatusText}\r\n"
            + $"Source: {item.Plan.SourcePath}\r\nDestination: {item.Plan.DestinationPath}\r\n"
            + item.Detail.Replace("\r\n", "\n").Replace("\n", "\r\n");
        resultDetails.ScrollToStart();
    }

    private void UpdateActionState()
    {
        generateButton.Enabled = !closing && !IsMoving;
        historyButton.Enabled = !closing && !IsMoving;
        stopButton.Enabled = IsMoving && moveCancellation is { IsCancellationRequested: false };
        moveButton.Enabled = !closing && CanBeginMove() && !IsMoving && !IsStale && items.Any(i => i.Status == PreviewStatus.Planned)
            && items.Where(i => i.Status == PreviewStatus.Planned).All(i => i.SourceSnapshot?.Identity is not null);
    }

    private static string Fingerprint(IEnumerable<OrganizationRule> rules)
        => JsonSerializer.Serialize(rules.Select(RuleValues.Normalize).ToArray());

    private async Task MoveFilesAsync()
    {
        if (closing || !CanBeginMove() || IsMoving || IsStale || !moveButton.Enabled) return;
        int approvedVersion = version;
        var approvedItems = items.ToArray();
        string approvedSource = sourceFolder;
        string? approvedRules = ruleFingerprint;
        bool started = false;
        using var cancellation = new CancellationTokenSource();
        moveCancellation = cancellation;
        IsMoving = true;
        UpdateActionState();
        try
        {
            MovementStateChanged?.Invoke(this, EventArgs.Empty);
            await beforeManualOperation();
            if (closing || IsDisposed || Disposing || approvedVersion != version || IsStale) return;
            // UI dışında düzenlenmiş JSON da onay öncesinde kontrol edilir.
            string currentRules = await Task.Run(() => Fingerprint(repository.Load()));
            if (closing || IsDisposed || Disposing || approvedVersion != version || IsStale) return;
            if (currentRules != approvedRules)
            {
                InvalidatePreview("Saved rules have changed.");
                return;
            }
            int planned = approvedItems.Count(i => i.Status == PreviewStatus.Planned);
            int conflicts = approvedItems.Count(i => i.Status == PreviewStatus.Conflict);
            int otherSkipped = approvedItems.Length - planned - conflicts;
            if (!confirmMove($"Planned moves: {planned:N0}\nConflicts (will not move): {conflicts:N0}\nOther skipped files: {otherSkipped:N0}\n\n"
                + "Files will be checked again. Changed or unsafe files will not be moved.\n"
                + "Only moves within the same local fixed NTFS volume are supported. Undo is available only when the history and file can be verified.\n\nMove these files now?")) return;
            if (closing || IsDisposed || Disposing || approvedVersion != version || IsStale) return;

            string confirmedRules = await Task.Run(() => Fingerprint(repository.Load()));
            if (closing || IsDisposed || Disposing || approvedVersion != version || IsStale) return;
            if (confirmedRules != approvedRules)
            {
                InvalidatePreview("Saved rules changed while confirmation was open.");
                return;
            }

            moveCancellation = cancellation;
            UpdateActionState();
            IsStale = true; // Aynı onaylı plan ikinci kez yürütülemez.
            started = true;
            stateLabel.Text = "Checking and moving files… Please wait for the operation to finish.";
            var request = new FileMoveRequest(approvedSource, approvedItems, IsPreviewCurrent: true, IsConfirmed: true);
            var result = await Task.Run(() => moveService.Execute(request, cancellation.Token));
            if (IsDisposed || Disposing) return;
            // Tamamlanan gerçek işlemler, önizleme değişse bile kendi bağlamında görünür kalır.
            lastMoveResult = result;
            BindMoveResults();
            var presentation = MoveResultPresenter.Create(result);
            string counts = presentation.Counts;
            bool sameVersion = approvedVersion == version;
            resultLabel.Text = $"Source: {approvedSource}\nApproved preview version: {approvedVersion} • "
                + presentation.Message + "\n" + counts + "\n" + presentation.UndoNotice
                + (sameVersion ? "" : "\nThese results belong to an earlier plan and do not change the current preview.");
            resultLabel.ForeColor = presentation.HasWarning ? EspressoTheme.Warning : EspressoTheme.Text;
            moveResultsTab.Text = UiText.LastMoveResults;
            if (sameVersion)
            {
                items = [];
                grid.DataSource = null;
                resultTabs.SelectedTab = moveResultsTab;
                stateLabel.Text = presentation.Message;
                stateLabel.ForeColor = presentation.HasWarning ? EspressoTheme.Warning : ForeColor;
                summaryLabel.Text = counts;
            }
            else moveResultsTab.Text = "Last Move Results (Previous Plan)";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException or ArgumentException or NotSupportedException)
        {
            if (IsDisposed || Disposing) return;
            string message = (started ? "Some files may have moved. Check source and destination folders, then generate a new preview. "
                : "The move did not start. Check rules and access permissions. ") + ex.Message;
            if (approvedVersion == version)
            {
                InvalidatePreview("Move preparation or result processing could not be completed.");
                stateLabel.Text = message;
                stateLabel.ForeColor = EspressoTheme.Error;
            }
            if (started)
            {
                resultLabel.Text = $"Last attempt: {approvedSource}\nPreview version: {approvedVersion}\n" + message
                    + "\nThe previous results below do not belong to this attempt.\n\n" + resultLabel.Text;
                moveResultsTab.Text = "Move Results / Last Attempt Failed";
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
