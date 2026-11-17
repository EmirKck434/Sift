using System.Drawing.Drawing2D;
using System.ComponentModel;

namespace Sift.Forms;

internal sealed class EspressoButton : Button
{
    private bool hovered;
    private bool pressed;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool IsNavigation { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool IsSelected { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string? Glyph { get; set; }

    internal EspressoButton()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); pressed = false; Invalidate(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) { pressed = true; Invalidate(); } }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); pressed = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 2 || Height < 2) return;
        Color fill = !Enabled ? EspressoTheme.Surface
            : IsNavigation ? (IsSelected ? EspressoTheme.Surface : hovered ? EspressoTheme.Hover : Parent?.BackColor ?? EspressoTheme.Sidebar)
            : pressed ? FlatAppearance.MouseDownBackColor : hovered ? FlatAppearance.MouseOverBackColor : BackColor;
        Color text = !Enabled ? EspressoTheme.Muted : IsNavigation ? (IsSelected ? EspressoTheme.Text : EspressoTheme.Muted) : ForeColor;
        e.Graphics.Clear(Parent?.BackColor ?? EspressoTheme.Background);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = EspressoLayout.Rounded(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), LogicalToDeviceUnits(6));
        using var brush = new SolidBrush(fill);
        e.Graphics.FillPath(brush, shape);
        if (!IsNavigation || Focused)
        {
            using var border = new Pen(Focused && Enabled ? EspressoTheme.Copper : EspressoTheme.Border);
            e.Graphics.DrawPath(border, shape);
        }
        var bounds = Rectangle.Inflate(ClientRectangle, -LogicalToDeviceUnits(8), -2);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        if (IsNavigation && Glyph is not null)
        {
            int size = LogicalToDeviceUnits(20);
            EspressoLayout.DrawGlyph(e.Graphics, new Rectangle(LogicalToDeviceUnits(12), (Height - size) / 2, size, size),
                Glyph, Enabled && IsSelected ? EspressoTheme.Copper : EspressoTheme.Muted);
            bounds.X = LogicalToDeviceUnits(42);
            bounds.Width = Math.Max(1, Width - bounds.X - LogicalToDeviceUnits(8));
            flags |= TextFormatFlags.Left;
        }
        else flags |= TextFormatFlags.HorizontalCenter;
        if (!ShowKeyboardCues) flags |= TextFormatFlags.HidePrefix;
        TextRenderer.DrawText(e.Graphics, Text, Font, bounds, text, flags);
    }
}
