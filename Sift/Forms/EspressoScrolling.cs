using System.ComponentModel;

namespace Sift.Forms;

// Yönetilen kaydırma: Win32 tema API'si, hook veya DLL çağrısı kullanmaz.
internal sealed class EspressoScrollBar : Control
{
    private int maximum, value, viewport = 1, dragOffset;
    private bool dragging, hovered;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Horizontal { get; init; }
    internal event EventHandler? ValueChanged;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int Value
    {
        get => value;
        set { int next = Math.Clamp(value, 0, maximum); if (this.value == next) return; this.value = next; Invalidate(); ValueChanged?.Invoke(this, EventArgs.Empty); }
    }
    internal EspressoScrollBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        AccessibleRole = AccessibleRole.ScrollBar; TabStop = true;
        BackColor = EspressoTheme.Surface;
    }
    internal void SetRange(int maximum, int viewport, int value)
    {
        this.maximum = Math.Max(0, maximum); this.viewport = Math.Max(1, viewport);
        Value = value; Invalidate();
    }
    private Rectangle Thumb
    {
        get
        {
            int length = Horizontal ? Width : Height;
            int size = Math.Min(length, Math.Max(LogicalToDeviceUnits(28), (int)((long)length * viewport / Math.Max(1L, (long)maximum + viewport))));
            int position = maximum == 0 ? 0 : (int)((long)(length - size) * value / maximum);
            return Horizontal ? new(position, 3, size, Math.Max(1, Height - 6)) : new(3, position, Math.Max(1, Width - 6), size);
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (maximum <= 0) return;
        using var brush = new SolidBrush(!Enabled ? EspressoTheme.Border : dragging || Focused ? EspressoTheme.Copper : hovered ? EspressoTheme.Muted : EspressoTheme.Border);
        var rect = Thumb;
        if (rect.Width > 0 && rect.Height > 0) { using var shape = EspressoLayout.Rounded(rect, 3); e.Graphics.FillPath(brush, shape); }
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return;
        Focus(); var thumb = Thumb; int coordinate = Horizontal ? e.X : e.Y;
        if (thumb.Contains(e.Location)) { dragging = true; dragOffset = coordinate - (Horizontal ? thumb.Left : thumb.Top); Capture = true; }
        else Value += coordinate < (Horizontal ? thumb.Left : thumb.Top) ? -viewport : viewport;
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e); if (!dragging) return;
        var thumb = Thumb;
        int travel = (Horizontal ? Width - thumb.Width : Height - thumb.Height);
        if (travel > 0) Value = (int)Math.Clamp((long)((Horizontal ? e.X : e.Y) - dragOffset) * maximum / travel, 0, maximum);
    }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; Capture = false; Invalidate(); }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) dragging = false; Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Value -= Math.Sign(e.Delta) * Math.Max(1, viewport / 5); }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int step = Math.Max(1, viewport / 10);
        switch (e.KeyCode)
        {
            case Keys.Up: case Keys.Left: Value -= step; break;
            case Keys.Down: case Keys.Right: Value += step; break;
            case Keys.PageUp: Value -= viewport; break;
            case Keys.PageDown: Value += viewport; break;
            case Keys.Home: Value = 0; break;
            case Keys.End: Value = maximum; break;
            default: return;
        }
        e.Handled = e.SuppressKeyPress = true;
    }
}

internal sealed class EspressoGridHost : UserControl
{
    private readonly DataGridView grid;
    private readonly EspressoScrollBar vertical = new() { Dock = DockStyle.Right, AccessibleName = "Scroll table vertically" };
    private readonly EspressoScrollBar horizontal = new() { Horizontal = true, Dock = DockStyle.Bottom, AccessibleName = "Scroll table horizontally" };
    private bool updating;

    internal EspressoGridHost(DataGridView grid)
    {
        this.grid = grid; Margin = grid.Margin; Dock = grid.Dock; Anchor = grid.Anchor;
        BackColor = EspressoTheme.Surface;
        grid.Margin = Padding.Empty; grid.Dock = DockStyle.Fill;
        grid.ScrollBars = ScrollBars.None;
        Controls.Add(grid); Controls.Add(vertical); Controls.Add(horizontal);
        vertical.ValueChanged += (_, _) =>
        {
            if (updating || grid.RowCount == 0) return;
            try { grid.FirstDisplayedScrollingRowIndex = Math.Min(vertical.Value, grid.RowCount - 1); }
            catch (InvalidOperationException) { UpdateBars(); }
        };
        horizontal.ValueChanged += (_, _) => { if (!updating) grid.HorizontalScrollingOffset = horizontal.Value; };
        grid.Scroll += (_, _) => UpdateBars();
        grid.HandleCreated += (_, _) => UpdateBars();
        grid.SizeChanged += (_, _) => UpdateBars();
        grid.DataBindingComplete += (_, _) => UpdateBars();
        grid.RowsAdded += (_, _) => UpdateBars(); grid.RowsRemoved += (_, _) => UpdateBars();
        grid.ColumnWidthChanged += (_, _) => UpdateBars(); grid.ColumnStateChanged += (_, _) => UpdateBars();
        grid.RowHeightChanged += (_, _) => UpdateBars();
        grid.MouseWheel += (_, e) =>
        {
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            if ((ModifierKeys & Keys.Shift) != 0) horizontal.Value -= Math.Sign(e.Delta) * LogicalToDeviceUnits(48);
            else vertical.Value -= Math.Sign(e.Delta) * Math.Max(1, SystemInformation.MouseWheelScrollLines < 0 ? grid.DisplayedRowCount(false) : SystemInformation.MouseWheelScrollLines);
        };
    }
    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); if (grid is not null) UpdateBars(); }
    private void UpdateBars()
    {
        if (updating || IsDisposed || grid.IsDisposed || !grid.IsHandleCreated || grid.ClientSize.Width <= 0) return;
        updating = true;
        try
        {
            int thickness = LogicalToDeviceUnits(14);
            vertical.Width = horizontal.Height = thickness;
            int displayed = Math.Max(1, grid.DisplayedRowCount(false));
            int availableHeight = grid.ClientSize.Height - grid.ColumnHeadersHeight;
            // Kısmen görünen tek satır da aşağı kaydırılarak tamamen erişilebilir kalır.
            bool needVertical = grid.Rows.GetRowsHeight(DataGridViewElementStates.Visible) > availableHeight;
            vertical.Visible = needVertical;
            int width = grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible);
            horizontal.Visible = width > grid.ClientSize.Width + 1;
            vertical.SetRange(Math.Max(0, grid.RowCount - displayed), displayed, Math.Max(0, grid.FirstDisplayedScrollingRowIndex));
            horizontal.SetRange(Math.Max(0, width - grid.ClientSize.Width), grid.ClientSize.Width, grid.HorizontalScrollingOffset);
        }
        finally { updating = false; }
    }
}

// Kural formu gibi içeriği büyüyen alanlar için native AutoScroll yerine koyu
// scrollbar. Tab ile odaklanan kontrol otomatik olarak görünür alana alınır.
internal sealed class EspressoScrollViewport : UserControl
{
    private readonly Panel clip = new() { Dock = DockStyle.Fill };
    private readonly EspressoScrollBar bar = new() { Dock = DockStyle.Right, AccessibleName = "Scroll rule fields" };
    private Control? content;
    private bool arranging;
    internal EspressoScrollViewport()
    {
        BackColor = clip.BackColor = EspressoTheme.Surface;
        Dock = DockStyle.Fill; Margin = Padding.Empty;
        Controls.Add(clip); Controls.Add(bar);
        bar.ValueChanged += (_, _) => { if (content is not null) content.Top = -bar.Value; };
    }
    internal void SetContent(Control control)
    {
        content = control; control.Dock = DockStyle.None; clip.Controls.Add(control);
        HookFocus(control); control.SizeChanged += (_, _) => PerformLayout(); PerformLayout();
    }
    internal void ScrollToStart() => bar.Value = 0;
    internal void ScrollBy(int pixels) => bar.Value += pixels;
    internal void EnsureVisible(Rectangle contentBounds)
    {
        if (contentBounds.Top < bar.Value) bar.Value = contentBounds.Top;
        else if (contentBounds.Bottom > bar.Value + clip.Height) bar.Value = contentBounds.Bottom - clip.Height;
    }
    private void HookFocus(Control control)
    {
        control.Enter += (_, _) =>
        {
            if (content is null || control == content) return;
            var rect = clip.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
            if (rect.Top < 0) bar.Value += rect.Top - LogicalToDeviceUnits(6);
            else if (rect.Bottom > clip.Height) bar.Value += rect.Bottom - clip.Height + LogicalToDeviceUnits(6);
        };
        control.ControlAdded += (_, e) => { if (e.Control is not null) HookFocus(e.Control); };
        foreach (Control child in control.Controls) HookFocus(child);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        bar.Value -= Math.Sign(e.Delta) * LogicalToDeviceUnits(64);
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        base.OnMouseWheel(e);
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (content is null || arranging) return;
        arranging = true;
        try
        {
            bar.Width = LogicalToDeviceUnits(14);
            // Ayrılmış şerit genişliği, scrollbar açılırken metnin yatay taşmasını önler.
            int width = Math.Max(1, ClientSize.Width - bar.Width);
            content.MaximumSize = new Size(width, 0);
            content.MinimumSize = new Size(width, 0);
            content.Width = width;
            int height = content.GetPreferredSize(new Size(width, 0)).Height;
            content.SetBounds(0, -bar.Value, width, height);
            bar.Enabled = height > ClientSize.Height;
            bar.SetRange(Math.Max(0, height - ClientSize.Height), ClientSize.Height, bar.Value);
        }
        finally { arranging = false; }
    }
}

internal sealed class EspressoDetailsBox : UserControl
{
    private readonly DetailText edit = new() { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.None, WordWrap = true };
    private readonly EspressoScrollViewport viewport = new();
    internal EspressoDetailsBox()
    {
        viewport.SetContent(edit); Controls.Add(viewport);
        edit.TextChanged += (_, _) => viewport.PerformLayout();
        edit.AccessibleName = "Operation details";
    }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (edit is not null) edit.Text = Text; }
    internal void ScrollToStart() { edit.SelectionStart = edit.SelectionLength = 0; viewport.ScrollToStart(); }

    private sealed class DetailText : TextBox
    {
        public override Size GetPreferredSize(Size proposedSize)
        {
            int width = Math.Max(1, proposedSize.Width);
            int height = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, Font,
                new Size(Math.Max(1, width - 8), int.MaxValue), TextFormatFlags.TextBoxControl | TextFormatFlags.WordBreak).Height;
            return new(width, Math.Max(Font.Height + 8, height + 8));
        }
    }
}
