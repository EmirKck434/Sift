namespace Sift.Forms;

// İç içe AutoSize/Percent tablolarının kısıtsız tercih yüksekliği yerine,
// alt girişin gerçekten kullanılabilir genişlikteki sarılmış yüksekliği alınır.
internal sealed class EspressoFieldGroup : Panel
{
    private readonly Control label, input;
    private bool arranging;
    internal EspressoFieldGroup(Control label, Control input)
    {
        this.label = label; this.input = input;
        Dock = DockStyle.Top; Margin = new Padding(0, 0, 0, 16);
        label.Dock = input.Dock = DockStyle.None;
        Controls.Add(label); Controls.Add(input);
        input.SizeChanged += (_, _) => { if (!arranging) { PerformLayout(); Parent?.PerformLayout(); } };
    }
    public override Size GetPreferredSize(Size proposedSize)
    {
        int width = Math.Max(1, proposedSize.Width > 1 ? proposedSize.Width : Width);
        int labelHeight = label.GetPreferredSize(new Size(width, 0)).Height;
        int inputWidth = Math.Max(1, width - input.Margin.Horizontal);
        return new(width, labelHeight + LogicalToDeviceUnits(8) + input.GetPreferredSize(new Size(inputWidth, 0)).Height + input.Margin.Vertical);
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        if (arranging || label is null || input is null) return;
        arranging = true;
        try
        {
            base.OnLayout(e);
            int width = Math.Max(1, ClientSize.Width);
            int labelHeight = label.GetPreferredSize(new Size(width, 0)).Height;
            label.SetBounds(0, 0, width, labelHeight);
            int inputWidth = Math.Max(1, width - input.Margin.Horizontal);
            foreach (var text in input.Controls.OfType<Label>()) text.MaximumSize = new Size(inputWidth, 0);
            input.SetBounds(input.Margin.Left, labelHeight + LogicalToDeviceUnits(8) + input.Margin.Top,
                inputWidth, input.GetPreferredSize(new Size(inputWidth, 0)).Height);
            Height = input.Bottom + input.Margin.Bottom;
        }
        finally { arranging = false; }
    }
}
