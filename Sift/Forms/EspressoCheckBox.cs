using System.Drawing.Drawing2D;

namespace Sift.Forms;

// CheckBox'ın klavye, erişilebilirlik ve CheckedChanged davranışı korunur.
internal sealed class EspressoCheckBox : CheckBox
{
    private bool hovered;
    internal EspressoCheckBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = true;
        Cursor = Cursors.Hand;
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        int available = MaximumSize.Width > 0
            ? Math.Max(1, MaximumSize.Width - LogicalToDeviceUnits(34) - Padding.Horizontal)
            : int.MaxValue;
        var text = TextRenderer.MeasureText(Text, Font, new Size(available, int.MaxValue), TextFormatFlags.WordBreak);
        return new(text.Width + LogicalToDeviceUnits(34) + Padding.Horizontal,
            Math.Max(text.Height + LogicalToDeviceUnits(10), LogicalToDeviceUnits(34)) + Padding.Vertical);
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        int side = LogicalToDeviceUnits(21);
        var box = new Rectangle(Padding.Left + LogicalToDeviceUnits(2), (Height - side) / 2, side, side);
        DrawBox(e.Graphics, box, CheckState, Enabled, hovered || Focused);
        var text = new Rectangle(box.Right + LogicalToDeviceUnits(9), 0,
            Math.Max(1, Width - box.Right - LogicalToDeviceUnits(9)), Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, text, Enabled ? EspressoTheme.Text : EspressoTheme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak
            | (ShowKeyboardCues ? 0 : TextFormatFlags.HidePrefix));
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -1, -1), EspressoTheme.Copper, BackColor);
    }

    internal static void DrawBox(Graphics g, Rectangle box, CheckState state, bool enabled, bool emphasis)
    {
        var saved = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool marked = state != CheckState.Unchecked;
        using var shape = EspressoLayout.Rounded(box, Math.Max(2, box.Width / 7f));
        using var fill = new SolidBrush(marked && enabled ? EspressoTheme.Copper : EspressoTheme.Sidebar);
        using var edge = new Pen(enabled && emphasis ? EspressoTheme.Copper : EspressoTheme.Muted, emphasis ? 2 : 1);
        g.FillPath(fill, shape); g.DrawPath(edge, shape);
        if (marked)
        {
            using var tick = new Pen(enabled ? EspressoTheme.Sidebar : EspressoTheme.Muted, Math.Max(2, box.Width / 9f))
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            if (state == CheckState.Indeterminate)
                g.DrawLine(tick, box.Left + box.Width * .25f, box.Top + box.Height * .5f, box.Left + box.Width * .75f, box.Top + box.Height * .5f);
            else g.DrawLines(tick, new PointF[] {
                new(box.Left + box.Width * .23f, box.Top + box.Height * .52f),
                new(box.Left + box.Width * .43f, box.Top + box.Height * .72f),
                new(box.Left + box.Width * .79f, box.Top + box.Height * .29f) });
        }
        g.Restore(saved);
    }
}
