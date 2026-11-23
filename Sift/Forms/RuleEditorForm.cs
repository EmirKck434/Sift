using System.Security;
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

    public OrganizationRule? SavedRule { get; private set; }

    public RuleEditorForm(OrganizationRule? rule = null)
    {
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

        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 3 };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var viewportCard = new EspressoCard { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var viewport = new EspressoScrollViewport();
        viewportCard.Controls.Add(viewport);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(0, 0, 0, 6), ColumnCount = 1, RowCount = 9
        };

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
            using var dialog = new FolderBrowserDialog { ShowNewFolderButton = false, Description = "Choose the rule's destination folder" };
            if (dialog.ShowDialog(this) == DialogResult.OK) targetBox.Text = dialog.SelectedPath;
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
        var save = new EspressoButton { Text = UiText.Save, AutoSize = true };
        var cancel = new EspressoButton { Text = UiText.Cancel, DialogResult = DialogResult.Cancel, AutoSize = true };
        save.Click += Save_Click;
        buttons.Controls.AddRange([save, cancel]);
        // Butonlar kaydırılan içerikten ayrıdır; kısa pencerede de erişilebilir kalır.
        viewport.SetContent(layout);
        shell.Controls.Add(EspressoLayout.Header(Text, "Choose conditions and a destination folder."), 0, 0);
        shell.Controls.Add(viewportCard, 0, 1);
        shell.Controls.Add(buttons, 0, 2);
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
        if (disposing) helpToolTip.Dispose();
        base.Dispose(disposing);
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
        if (nameCondition.Checked && (!keywordsControl.CommitPending(out var nameError) || keywordsControl.Values.Count == 0))
        {
            Sift.Forms.AppDialog.Show(this, nameError ?? "Add at least one keyword.", "Rule Validation");
            return;
        }
        if (extensionCondition.Checked && (!extensionsControl.CommitPending(out var extensionError) || extensionsControl.Values.Count == 0))
        {
            Sift.Forms.AppDialog.Show(this, extensionError ?? "Add at least one extension.", "Rule Validation");
            return;
        }
        decimal bytes = sizeBox.Value * (unitBox.SelectedIndex == 0 ? 1024m : 1024m * 1024);
        if (sizeCondition.Checked && bytes > long.MaxValue)
        {
            Sift.Forms.AppDialog.Show(this, "The size value is too large.", "Rule Validation");
            return;
        }
        string targetPath;
        try
        {
            targetPath = PreviewPathService.NormalizeFolder(targetBox.Text.Trim());
            // Eksik bölümler kabul edilir; mevcut üstlerde dosya/bağlantı veya erişim hatası reddedilir.
            // Bu kontroller yalnızca okur. Kural kaydetmek hedef klasörü oluşturmaz.
            PreviewPathService.CheckFolderAncestors(targetPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException or SecurityException)
        {
            Sift.Forms.AppDialog.Show(this, "The destination path is unavailable. Enter a full folder path.\n" + ex.Message,
                "Rule Validation", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            targetBox.Focus();
            return;
        }
        targetBox.Text = targetPath;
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
            Sift.Forms.AppDialog.Show(this, error, "Rule Validation", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        SavedRule = rule;
        DialogResult = DialogResult.OK;
    }
}
