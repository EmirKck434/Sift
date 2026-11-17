using System.Drawing.Drawing2D;

namespace Sift.Forms;

// Label tabanlı kalır; standart WinForms ToolTip ve erişilebilir ad desteğini kullanır.
public sealed class HelpIcon : Label
{
    public HelpIcon()
    {
        Text = "?";
        AutoSize = false;
        Size = new Size(18, 18);
        BackColor = Color.Transparent;
        ForeColor = EspressoTheme.Muted;
        Cursor = Cursors.Help;
        Margin = new Padding(6, 4, 0, 0);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var circle = new Rectangle(1, 1, Width - 3, Height - 3);
        using var background = new SolidBrush(EspressoTheme.Surface);
        using var border = new Pen(EspressoTheme.Border);
        e.Graphics.FillEllipse(background, circle);
        e.Graphics.DrawEllipse(border, circle);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}
