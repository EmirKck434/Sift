using Sift.Services;

namespace Sift.Forms;

// Her değer ayrı eklenir; etiket üzerindeki × yalnızca bu değeri listeden çıkarır.
public sealed class RuleValueListControl : UserControl
{
    private readonly bool extensions;
    private readonly List<string> values = [];
    private readonly TextBox input = new() { Dock = DockStyle.Fill };
    private readonly FlowLayoutPanel chips = new()
    {
        WrapContents = true, Margin = Padding.Empty, Visible = false
    };
    private readonly Label errorLabel = new()
    {
        ForeColor = EspressoTheme.Error,
        Margin = Padding.Empty, Visible = false
    };
    private readonly TableLayoutPanel entry = new()
    {
        ColumnCount = 2, Margin = Padding.Empty
    };
    private bool arranging;

    public IReadOnlyList<string> Values => values.AsReadOnly();
    public string PendingText => input.Text;

    public RuleValueListControl(bool extensions)
    {
        this.extensions = extensions;
        Dock = DockStyle.Top;
        Margin = new Padding(0, 0, 0, 10);
        entry.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        entry.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        input.PlaceholderText = extensions ? "pdf or .pdf" : "Example: lecture";
        input.AccessibleName = extensions ? "Extension to add" : "Keyword to add";
        input.Margin = new Padding(0, 3, 6, 3);
        var add = new EspressoButton { Text = "Add", AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        add.Click += (_, _) => AddInput();
        input.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            AddInput();
        };
        entry.Controls.Add(input, 0, 0);
        entry.Controls.Add(add, 1, 0);
        Controls.AddRange([entry, chips, errorLabel]);
        errorLabel.TextChanged += (_, _) => PerformLayout();
        EspressoTheme.Apply(this);
        errorLabel.ForeColor = EspressoTheme.Error;
        PerformLayout();
    }

    public override Size GetPreferredSize(Size proposedSize) => new(Width, Height);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (arranging || ClientSize.Width <= 0 || entry.Controls.Count == 0) return;
        arranging = true;
        try
        {
            int width = ClientSize.Width;
            int gap = LogicalToDeviceUnits(4);
            int entryHeight = Math.Max(input.PreferredHeight + LogicalToDeviceUnits(6),
                entry.Controls[1].GetPreferredSize(Size.Empty).Height);
            entry.SetBounds(0, 0, width, entryHeight);
            int height = entryHeight;
            foreach (Control chip in chips.Controls)
                chip.MaximumSize = new Size(width, 0);
            chips.Visible = values.Count > 0;
            if (values.Count > 0)
            {
                // Gerçek sarılmış satırların alt sınırını kullanmak, iç içe AutoSize
                // panellerinin gereksiz yükseklik biriktirmesini önler.
                chips.SetBounds(0, height + gap, width, Math.Max(1, chips.Height));
                chips.PerformLayout();
                chips.Height = chips.Controls.Cast<Control>().Max(c => c.Bottom + c.Margin.Bottom);
                height = chips.Bottom;
            }
            else chips.Height = 0;
            errorLabel.Visible = errorLabel.Text.Length > 0;
            if (errorLabel.Text.Length > 0)
            {
                int errorHeight = TextRenderer.MeasureText(errorLabel.Text, Font, new Size(width, 0), TextFormatFlags.WordBreak).Height;
                errorLabel.SetBounds(0, height + gap, width, errorHeight);
                height = errorLabel.Bottom;
            }
            Height = height;
        }
        finally { arranging = false; }
    }

    public bool TryAdd(string value, out string? error)
    {
        error = null;
        value = value.Trim();
        if (value.Length == 0) error = "Enter a value first.";
        else if (extensions && !RuleValues.IsValidExtension(value)) error = "Add each extension separately, such as pdf or .pdf.";
        else
        {
            if (extensions) value = RuleValues.NormalizeExtension(value);
            if (values.Contains(value, StringComparer.OrdinalIgnoreCase)) error = "This value has already been added.";
        }
        if (error is not null) return false;
        values.Add(value);
        var chip = new EspressoButton
        {
            Text = value + "  ×", AutoSize = true,
            FlatStyle = FlatStyle.Flat, AccessibleName = value + " — remove value",
            AutoEllipsis = true, MaximumSize = new Size(Math.Max(1, ClientSize.Width), 0),
            Margin = new Padding(0, 5, 5, 0)
        };
        EspressoTheme.StyleButton(chip);
        chip.Click += (_, _) =>
        {
            values.Remove(value);
            chips.Controls.Remove(chip);
            chip.Dispose();
            chips.Visible = values.Count > 0;
            errorLabel.Text = "";
            PerformLayout();
        };
        chips.Controls.Add(chip);
        chips.Visible = true;
        PerformLayout();
        return true;
    }

    public void LoadValues(IEnumerable<string> initialValues)
    {
        foreach (var value in initialValues)
            if (!TryAdd(value, out var error)) throw new ArgumentException(error, nameof(initialValues));
    }

    public bool CommitPending(out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(input.Text)) return true;
        if (!TryAdd(input.Text, out error)) return false;
        input.Clear();
        errorLabel.Text = "";
        return true;
    }

    private void AddInput()
    {
        if (TryAdd(input.Text, out var error)) input.Clear();
        errorLabel.Text = error ?? "";
        input.Focus();
    }
}
