using System.Drawing.Drawing2D;

namespace Sift.Forms;

internal static class EspressoLayout
{
    internal static Control Header(string title, string description)
    {
        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, 0, 16) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.Controls.Add(new Label { Text = title, AutoSize = true, Dock = DockStyle.Top, Font = new Font("Segoe UI", 20, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) });
        header.Controls.Add(new Label { Text = description, AutoSize = true, Dock = DockStyle.Top, ForeColor = EspressoTheme.Muted, Margin = Padding.Empty });
        return header;
    }

    internal static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        float d = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    // Basit gezinme işaretleri; yeni logo veya uygulama ikonu oluşturulmaz.
    internal static void DrawGlyph(Graphics graphics, Rectangle bounds, string kind, Color color)
    {
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TranslateTransform(bounds.Left, bounds.Top);
        graphics.ScaleTransform(bounds.Width / 24f, bounds.Height / 24f);
        using var pen = new Pen(color, 1.6f) { LineJoin = LineJoin.Round };
        if (kind == "folder")
        {
            graphics.DrawLines(pen, new Point[] { new(3, 7), new(3, 19), new(21, 19), new(21, 9), new(11, 9), new(9, 5), new(3, 5), new(3, 7) });
            graphics.DrawLine(pen, 3, 11, 21, 11);
        }
        else if (kind == "filter")
            graphics.DrawLines(pen, new Point[] { new(3, 5), new(21, 5), new(14, 12), new(14, 20), new(10, 18), new(10, 12), new(3, 5) });
        else if (kind == "eye")
        {
            graphics.DrawBezier(pen, 2, 12, 7, 3, 17, 3, 22, 12);
            graphics.DrawBezier(pen, 2, 12, 7, 21, 17, 21, 22, 12);
            graphics.DrawEllipse(pen, 9, 9, 6, 6);
        }
        else if (kind == "settings")
        {
            graphics.DrawEllipse(pen, 5, 5, 14, 14);
            graphics.DrawEllipse(pen, 9, 9, 6, 6);
            graphics.DrawLine(pen, 12, 2, 12, 5); graphics.DrawLine(pen, 12, 19, 12, 22);
            graphics.DrawLine(pen, 2, 12, 5, 12); graphics.DrawLine(pen, 19, 12, 22, 12);
        }
        else if (kind == "automatic")
        {
            graphics.DrawLines(pen, new Point[] { new(4, 8), new(8, 4), new(18, 4), new(21, 8) });
            graphics.DrawLines(pen, new Point[] { new(21, 3), new(21, 8), new(16, 8) });
            graphics.DrawLines(pen, new Point[] { new(20, 16), new(16, 20), new(6, 20), new(3, 16) });
            graphics.DrawLines(pen, new Point[] { new(3, 21), new(3, 16), new(8, 16) });
        }
        else
        {
            graphics.DrawPolygon(pen, new Point[] { new(3, 8), new(12, 3), new(21, 8), new(12, 13) });
            graphics.DrawLines(pen, new Point[] { new(3, 13), new(12, 18), new(21, 13) });
        }
        graphics.Restore(state);
    }
}

internal sealed class EspressoCard : Panel
{
    internal EspressoCard()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = EspressoTheme.Surface;
        Padding = new Padding(16);
        Margin = new Padding(0, 0, 0, 14);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? EspressoTheme.Background);
        if (Width < 2 || Height < 2) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = EspressoLayout.Rounded(new RectangleF(0, 0, Width - 1, Height - 1), LogicalToDeviceUnits(10));
        using var brush = new SolidBrush(BackColor);
        e.Graphics.FillPath(brush, shape);
    }
}
