using System.Security;
using System.Diagnostics;
using System.Text.Json;
using Sift.Models;
using Sift.Services;

namespace Sift.Forms;

public sealed class RuleEditorForm : Form
{
    private readonly TextBox nameBox = new() { Dock = DockStyle.Fill };
    private readonly TextBox targetBox = new()
    {
        Dock = DockStyle.Fill, PlaceholderText = @"Example: C:\Documents\Courses",
        AccessibleName = "Destination folder path"
    };
    private readonly EspressoCheckBox activeBox = new() { Text = "Rule is active", AutoSize = true };
    private readonly EspressoCheckBox nameCondition = new() { Text = UiText.FileName, AutoSize = true };
    private readonly EspressoCheckBox extensionCondition = new() { Text = UiText.Extensions, AutoSize = true };
    private readonly EspressoCheckBox sizeCondition = new() { Text = "File Size", AutoSize = true };
    private readonly EspressoCheckBox dateCondition = new() { Text = "Date Modified", AutoSize = true };
    private readonly RuleValueListControl keywordsControl = new(false);
    private readonly RuleValueListControl extensionsControl = new(true);
    private readonly ToolTip helpToolTip = new() { AutoPopDelay = 15000, InitialDelay = 300, ReshowDelay = 100, ShowAlways = true };
    private readonly EspressoNumericUpDown sizeBox = new() { DecimalPlaces = 2, Maximum = 1_000_000_000, Width = 130, ThousandsSeparator = true };
    private readonly EspressoComboBox sizeComparisonBox = new() { Width = 145 };
    private readonly EspressoComboBox unitBox = new() { Width = 65 };
    private readonly EspressoComboBox dateComparisonBox = new() { Width = 115 };
    private readonly EspressoDatePicker datePicker = new() { Width = 130 };
    private readonly Guid ruleId;
    private readonly long? originalSize;
    private bool sizeEdited;
    private readonly Action<string> validateDestination;
    private readonly TimeSpan validationTimeout;
    private readonly System.Windows.Forms.Timer validationTimer = new() { Interval = 50 };
    private readonly Label validationStatus = new() { AutoSize = true, AutoEllipsis = true, Dock = DockStyle.Top, ForeColor = EspressoTheme.Muted, Margin = new Padding(0, 6, 0, 4) };
    private readonly EspressoButton save = new() { Text = UiText.Save, AutoSize = true };
    private readonly EspressoButton cancel = new() { Text = UiText.Cancel, DialogResult = DialogResult.Cancel, AutoSize = true };
    private Control inputPanel = null!;
    private ValidationAttempt? validation;
    private int validationVersion;
    private bool editorClosed, closeRequested, handlingFormClosing, applyingResult, startingValidation;
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    public bool IsValidating { get; private set; }
    public string ValidationError { get; private set; } = "";

    public OrganizationRule? SavedRule { get; private set; }

    public RuleEditorForm(OrganizationRule? rule = null, Action<string>? validateDestination = null, TimeSpan? validationTimeout = null)
    {
        this.validateDestination = validateDestination ?? PreviewPathService.CheckFolderAncestors;
        this.validationTimeout = validationTimeout ?? TimeSpan.FromSeconds(30);
        if (this.validationTimeout < TimeSpan.FromMilliseconds(1) || this.validationTimeout > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(validationTimeout));
        validationTimer.Tick += (_, _) => PollValidation();
        Text = rule is null ? UiText.NewRule : UiText.EditRule;
        Size = new Size(820, 680);
        MinimumSize = new Size(660, 460);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 10F);
        BackColor = EspressoTheme.Background;
        AutoScaleMode = AutoScaleMode.Font;
        MinimizeBox = false;
        MaximizeBox = false;
        ruleId = rule?.Id ?? Guid.NewGuid();
        originalSize = rule?.SizeInBytes;

        sizeComparisonBox.Items.AddRange(["Greater than (>)", "Less than (<)"]);
        unitBox.Items.AddRange(["KB", "MB"]);
        dateComparisonBox.Items.AddRange(["Before", "After"]);
        sizeComparisonBox.SelectedIndex = (int)(rule?.SizeComparison ?? SizeComparison.GreaterThan);
        dateComparisonBox.SelectedIndex = (int)(rule?.DateComparison ?? DateComparison.Before);
        unitBox.SelectedIndex = 0;
        nameBox.Text = rule?.Name ?? "";
        targetBox.Text = rule?.TargetFolder ?? "";
        activeBox.Checked = rule?.IsActive ?? true;
        if (rule is not null)
        {
            keywordsControl.LoadValues(RuleValues.GetKeywords(rule));
            extensionsControl.LoadValues(RuleValues.GetExtensions(rule));
        }
        nameCondition.Checked = keywordsControl.Values.Count > 0;
        extensionCondition.Checked = extensionsControl.Values.Count > 0;
        sizeCondition.Checked = originalSize is not null;
        dateCondition.Checked = rule?.ModifiedDate is not null;
        // Büyük, dışarıdan yüklenmiş eşikler de düzenlemede kaybolmaz.
        sizeBox.Maximum = Math.Max(sizeBox.Maximum, (originalSize ?? 0) / 1024m);
        sizeBox.Value = Math.Round((originalSize ?? 0) / 1024m, 2);
        if (rule?.ModifiedDate is DateTime date)
            datePicker.Value = date < datePicker.MinDate ? datePicker.MinDate : date > datePicker.MaxDate ? datePicker.MaxDate : date;
        sizeBox.ValueChanged += (_, _) => sizeEdited = true;
        unitBox.SelectedIndexChanged += (_, _) => sizeEdited = true;

        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 4 };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var viewportCard = new EspressoCard { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var viewport = new EspressoScrollViewport();
        viewportCard.Controls.Add(viewport);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(0, 0, 0, 6), ColumnCount = 1, RowCount = 9
        };
        inputPanel = layout;

        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 9; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var nameGroup = FieldGroup(new Label { Text = UiText.RuleName, AutoSize = true }, nameBox);
        layout.Controls.Add(nameGroup, 0, 0);
        nameBox.Margin = new Padding(0, 3, 0, 10);

        var targetLabel = WithHelp(new Label { Text = UiText.DestinationFolder, AutoSize = true },
            "Where matching files will be moved, not the folder to scan. Enter a path or use Browse. A missing folder is created only after you approve a move.");
        var targetPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 0, 0, 14)
        };
        targetPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        targetPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        targetBox.Margin = new Padding(0, 3, 6, 3);
        var browse = new EspressoButton { Text = UiText.Browse, AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        browse.Click += (_, _) =>
        {
            if (editorClosed || closeRequested || handlingFormClosing || IsValidating || applyingResult) return;
            using var dialog = new FolderBrowserDialog { ShowNewFolderButton = false, Description = "Choose the rule's destination folder" };
            var result = dialog.ShowDialog(this);
            if (result == DialogResult.OK && !editorClosed && !IsDisposed && !Disposing) targetBox.Text = dialog.SelectedPath;
        };
        targetPanel.Controls.Add(targetBox, 0, 0);
        targetPanel.Controls.Add(browse, 1, 0);
        var targetHint = new Label
        {
            Text = "Enter a full path or use Browse. Missing folders are created only during an approved move.",
            AutoSize = true, Dock = DockStyle.Top, ForeColor = EspressoTheme.Muted,
            Margin = new Padding(0, 3, 0, 0)
        };
        targetPanel.Controls.Add(targetHint, 0, 1);
        targetPanel.SetColumnSpan(targetHint, 2);
        layout.Controls.Add(FieldGroup(targetLabel, targetPanel), 0, 1);
        AddCondition(layout, 2, nameCondition, keywordsControl,
            "Add keywords individually. The file name must contain at least one keyword. Matching is not case-sensitive.");
        AddCondition(layout, 3, extensionCondition, extensionsControl,
            "Add extensions individually, such as pdf or pptx. A leading dot is added automatically. Any listed extension can match.");
        var sizePanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 10)
        };
        sizePanel.Controls.AddRange([sizeComparisonBox, sizeBox, unitBox]);
        AddCondition(layout, 4, sizeCondition, sizePanel,
            "The file size must be greater or less than this value. Equal sizes do not match. 1 MB = 1024 KB.");
        var datePanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 10)
        };
        datePanel.Controls.AddRange([dateComparisonBox, datePicker]);
        AddCondition(layout, 5, dateCondition, datePanel,
            "The file's last modified date must be before or after this date. The same day does not match; the time is ignored.");
        var help = new Label
        {
            Text = "Any value within a list can match. All enabled condition types must match. Example: (lecture OR course) AND (.pdf OR .pptx). Click a tag to remove it.",
            Dock = DockStyle.Top, AutoSize = true, ForeColor = EspressoTheme.Muted,
            Margin = new Padding(0, 4, 0, 12)
        };
        layout.Controls.Add(help, 0, 6);
        layout.Layout += (_, _) => help.MaximumSize = new Size(Math.Max(1, layout.ClientSize.Width), 0);

        layout.Controls.Add(WithHelp(activeBox,
            "Active rules are used to match files. Inactive rules remain saved but are not applied."), 0, 7);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Padding = new Padding(16, 8, 16, 12), Margin = Padding.Empty,
            BackColor = EspressoTheme.Background
        };
        save.Click += Save_Click;
        cancel.Click += (_, _) => RequestValidationCancellation();
        buttons.Controls.AddRange([save, cancel]);
        // Butonlar kaydırılan içerikten ayrıdır; kısa pencerede de erişilebilir kalır.
        viewport.SetContent(layout);
        shell.Controls.Add(EspressoLayout.Header(Text, "Choose conditions and a destination folder."), 0, 0);
        shell.Controls.Add(viewportCard, 0, 1);
        shell.Controls.Add(validationStatus, 0, 2);
        shell.Controls.Add(buttons, 0, 3);
        shell.Layout += (_, _) => validationStatus.MaximumSize = new Size(Math.Max(1, shell.ClientSize.Width - shell.Padding.Horizontal), LogicalToDeviceUnits(80));
        AcceptButton = save;
        CancelButton = cancel;
        Controls.Add(shell);
        EspressoTheme.Apply(this);
        EspressoTheme.StyleButton(save, primary: true);
        buttons.BackColor = EspressoTheme.Background;
        targetHint.ForeColor = help.ForeColor = EspressoTheme.Muted;
        helpToolTip.BackColor = EspressoTheme.Surface;
        helpToolTip.ForeColor = EspressoTheme.Text;
    }

    private Control WithHelp(Control label, string explanation)
    {
        label.Margin = new Padding(0, 3, 0, 0);
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false, Margin = new Padding(0, 0, 8, 10)
        };
        var icon = new HelpIcon { AccessibleName = label.Text + " help" };
        helpToolTip.SetToolTip(icon, explanation);
        panel.Controls.Add(label);
        panel.Controls.Add(icon);
        return panel;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            AbandonValidation();
            validationTimer.Dispose();
            helpToolTip.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (handlingFormClosing) { e.Cancel = true; return; }
        handlingFormClosing = true;
        bool accepted = !closeRequested && DialogResult == DialogResult.OK && SavedRule is not null;
        try
        {
            if (!accepted) RequestValidationCancellationCore();
            else closeRequested = true;
            try { base.OnFormClosing(e); }
            catch (Exception ex)
            {
                e.Cancel = true;
                RestoreAfterCloseVeto("Closing could not be completed. " + ex.Message);
                return;
            }
            if (editorClosed || IsDisposed || Disposing) return;
            if (e.Cancel) { RestoreAfterCloseVeto("Closing was cancelled."); return; }
            AbandonValidation();
            if (!accepted) { SavedRule = null; DialogResult = DialogResult.Cancel; }
        }
        finally { handlingFormClosing = false; }
    }

    private void RequestValidationCancellation()
    {
        if (handlingFormClosing || editorClosed || IsDisposed || Disposing) return;
        RequestValidationCancellationCore();
    }

    private void RequestValidationCancellationCore()
    {
        closeRequested = true;
        SavedRule = null;
        validationVersion++;
        if (validation is { } pending) pending.InvalidatedByClose = true;
        IsValidating = false;
        validationTimer.Stop();
    }

    private void RestoreAfterCloseVeto(string message)
    {
        if (editorClosed || IsDisposed || Disposing) return;
        SavedRule = null;
        validationVersion++;
        if (validation is { } pending) pending.InvalidatedByClose = true;
        bool reading = validation is { } active && !active.Check.TryGetResult(out _);
        if (!reading) validation = null;
        IsValidating = false;
        closeRequested = false;
        DialogResult = DialogResult.None;
        try
        {
            inputPanel.Enabled = true;
            save.Enabled = !reading;
            if (reading) validationTimer.Start(); else validationTimer.Stop();
        }
        catch (Exception ex) { message += " Interface update failed: " + ex.Message; }
        // Never revive the cancelled attempt. Polling only waits for its slot to become reusable.
        ShowValidationError(message + (reading
            ? " The previous destination check is still running. Cancel remains available; wait before retrying Save."
            : " Your input is preserved. Review the rule and select Save again."));
    }

    private void AbandonValidation()
    {
        editorClosed = true;
        closeRequested = true;
        validationVersion++;
        validation = null;
        IsValidating = false;
        // Already-started disk I/O is not forcibly cancelled or awaited. Its exceptions are observed by the check.
        validationTimer.Stop();
    }

    private void AddCondition(TableLayoutPanel layout, int row, CheckBox condition, Control input, string explanation)
    {
        var group = FieldGroup(WithHelp(condition, explanation), input);
        input.Margin = new Padding(30, 0, 0, 0);
        layout.Controls.Add(group, 0, row);
        input.Enabled = condition.Checked;
        condition.CheckedChanged += (_, _) => input.Enabled = condition.Checked;
    }

    private static Control FieldGroup(Control label, Control input)
        => new EspressoFieldGroup(label, input);

    private void Save_Click(object? sender, EventArgs e)
    {
        if (editorClosed || closeRequested || handlingFormClosing || IsDisposed || Disposing || startingValidation) return;
        startingValidation = true;
        try { StartValidation(); }
        finally { startingValidation = false; }
    }

    private void StartValidation()
    {
        if (!editorClosed && !closeRequested && !IsDisposed && !Disposing && validation is { } previous
            && (previous.Expired || previous.InvalidatedByClose) && previous.Check.TryGetResult(out _)) PollValidation();
        if (editorClosed || closeRequested || handlingFormClosing || IsDisposed || Disposing || IsValidating || validation is not null || applyingResult) return;
        if (nameCondition.Checked && (!keywordsControl.CommitPending(out var nameError) || keywordsControl.Values.Count == 0))
        {
            ShowValidationError(nameError ?? "Add at least one keyword.");
            return;
        }
        if (extensionCondition.Checked && (!extensionsControl.CommitPending(out var extensionError) || extensionsControl.Values.Count == 0))
        {
            ShowValidationError(extensionError ?? "Add at least one extension.");
            return;
        }
        decimal bytes = sizeBox.Value * (unitBox.SelectedIndex == 0 ? 1024m : 1024m * 1024);
        if (sizeCondition.Checked && bytes > long.MaxValue)
        {
            ShowValidationError("The size value is too large.");
            return;
        }
        string targetPath;
        try
        {
            targetPath = PreviewPathService.NormalizeFolder(targetBox.Text.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException or SecurityException)
        {
            ShowValidationError("The destination path is unavailable. Enter a full folder path. " + ex.Message);
            targetBox.Focus();
            return;
        }
        var rule = new OrganizationRule
        {
            Id = ruleId, Name = nameBox.Text.Trim(), TargetFolder = targetPath,
            IsActive = activeBox.Checked,
            Keywords = nameCondition.Checked ? keywordsControl.Values.ToList() : [],
            Extensions = extensionCondition.Checked ? extensionsControl.Values.ToList() : [],
            SizeInBytes = sizeCondition.Checked ? (!sizeEdited && originalSize.HasValue ? originalSize : (long)bytes) : null,
            SizeComparison = (SizeComparison)sizeComparisonBox.SelectedIndex,
            ModifiedDate = dateCondition.Checked ? datePicker.Value.Date : null,
            DateComparison = (DateComparison)dateComparisonBox.SelectedIndex
        };
        if (RuleValidation.GetError(rule) is string error)
        {
            ShowValidationError(error);
            return;
        }
        try
        {
            ValidationError = "";
            SavedRule = null;
            var signature = CaptureSignature();
            var version = ++validationVersion;
            IsValidating = true;
            inputPanel.Enabled = false;
            save.Enabled = false;
            validationStatus.Text = "Checking destination…";
            validationStatus.ForeColor = EspressoTheme.Muted;
            if (editorClosed || closeRequested || IsDisposed || Disposing || version != validationVersion) return;
            long started = Stopwatch.GetTimestamp();
            if (!RuleDestinationCheck.TryStart(targetPath, out var check, validateDestination))
            { EndWithError(RuleDestinationCheck.CapacityMessage); return; }
            validation = new(version, rule, signature, started, check!);
            validationTimer.Start();
        }
        catch (Exception ex) { EndWithError("The destination check could not be started. " + ex.Message); }
    }

    // A UI timer owns delivery: workers never Post/Send to a modal/disposed UI context.
    private void PollValidation()
    {
        if (editorClosed || closeRequested || handlingFormClosing || IsDisposed || Disposing || applyingResult || validation is not { } attempt) return;
        try
        {
            if (Environment.CurrentManagedThreadId != ownerThread)
                throw new InvalidOperationException("Destination results must be applied on the editor's UI thread.");
            if (!attempt.Check.TryGetResult(out var result))
            {
                if (!attempt.InvalidatedByClose && !attempt.Expired && Stopwatch.GetElapsedTime(attempt.Started) >= validationTimeout)
                {
                    attempt.Expired = true;
                    IsValidating = false;
                    inputPanel.Enabled = true;
                    ShowValidationError("The destination check timed out. The disk read may still be running. Cancel is available; wait for it to finish before retrying.");
                }
                return;
            }
            applyingResult = true;
            validation = null;
            validationTimer.Stop();
            IsValidating = false;
            inputPanel.Enabled = true;
            save.Enabled = true;
            if (editorClosed || closeRequested || IsDisposed || Disposing) return;
            if (attempt.InvalidatedByClose)
            { ShowValidationError("The cancelled destination check has finished. Review the rule and select Save again."); return; }
            if (attempt.Version != validationVersion) return;
            if (attempt.Expired || Stopwatch.GetElapsedTime(attempt.Started, result!.CompletedTimestamp) >= validationTimeout)
            { ShowValidationError("The destination check timed out. Review the path and select Save to try again; no rule was accepted."); return; }
            if (result.Error is { } error)
            { ShowValidationError("The destination could not be verified. No rule was accepted. " + error.Message); return; }
            if (attempt.Signature != CaptureSignature())
            { ShowValidationError("The rule changed during the destination check. Review it and select Save again."); return; }
            validationStatus.Text = "Destination checked.";
            // UI event handlers may process nested Cancel/Close or alter fields.
            if (editorClosed || closeRequested || IsDisposed || Disposing || attempt.Version != validationVersion || attempt.Signature != CaptureSignature()) return;
            SavedRule = attempt.Rule;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) { EndWithError("The destination check result could not be applied. No rule was accepted. " + ex.Message); }
        finally { applyingResult = false; }
    }

    private string CaptureSignature() => JsonSerializer.Serialize(new
    {
        Name = nameBox.Text, Target = targetBox.Text, Active = activeBox.Checked,
        NameCondition = nameCondition.Checked, ExtensionCondition = extensionCondition.Checked,
        SizeCondition = sizeCondition.Checked, DateCondition = dateCondition.Checked,
        Keywords = keywordsControl.Values.ToArray(), Extensions = extensionsControl.Values.ToArray(),
        PendingKeyword = keywordsControl.PendingText, PendingExtension = extensionsControl.PendingText,
        Size = sizeBox.Value, Unit = unitBox.SelectedIndex, SizeEdited = sizeEdited,
        SizeComparison = sizeComparisonBox.SelectedIndex, Date = datePicker.Value, DateComparison = dateComparisonBox.SelectedIndex
    });

    private void EndWithError(string error)
    {
        SavedRule = null;
        if (editorClosed || IsDisposed || Disposing) return;
        bool stillReading = validation is { } pending && !pending.Check.TryGetResult(out _);
        if (stillReading) validation!.Expired = true;
        else { validation = null; validationTimer.Stop(); }
        IsValidating = false;
        DialogResult = DialogResult.None;
        // If UI timer delivery itself failed, a later explicit Save can observe a finished
        // abandoned read. The handler still rejects overlap while that read is running.
        try { inputPanel.Enabled = true; save.Enabled = true; }
        catch (Exception ex) { error += " Interface update failed: " + ex.Message; }
        ShowValidationError(error);
    }

    private void ShowValidationError(string error)
    {
        ValidationError = error;
        if (editorClosed || IsDisposed || Disposing) return;
        // Keep a readable error state without opening repeated modal dialogs from timer callbacks.
        try
        {
            validationStatus.Text = error;
            validationStatus.ForeColor = EspressoTheme.Error;
            validationStatus.AccessibleDescription = error;
            helpToolTip.SetToolTip(validationStatus, error);
        }
        catch (Exception ex) { ValidationError += " Error display failed: " + ex.Message; }
    }

    private sealed class ValidationAttempt(int version, OrganizationRule rule, string signature, long started, RuleDestinationCheck check)
    {
        public int Version { get; } = version;
        public OrganizationRule Rule { get; } = rule;
        public string Signature { get; } = signature;
        public long Started { get; } = started;
        public RuleDestinationCheck Check { get; } = check;
        public bool Expired { get; set; }
        public bool InvalidatedByClose { get; set; }
    }
}
