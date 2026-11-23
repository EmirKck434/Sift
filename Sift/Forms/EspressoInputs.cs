using System.Globalization;
using System.ComponentModel;

namespace Sift.Forms;

// Küçük seçim listeleri için native beyaz ok yerine yönetilen düğme/popup.
internal sealed class EspressoComboBox : Button
{
    private readonly OptionList list = new() { BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false };
    private readonly EspressoScrollViewport listViewport = new();
    private readonly ToolStripDropDown popup = new() { Padding = Padding.Empty, AutoSize = false };
    private readonly ToolStripControlHost host;
    private bool hovered;
    private int previousSelection;
    private string search = "";
    private long lastTyped;
    internal ListBox.ObjectCollection Items => list.Items;
    internal event EventHandler? SelectedIndexChanged;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int SelectedIndex { get => list.SelectedIndex; set => list.SelectedIndex = value; }

    internal EspressoComboBox()
    {
        AutoSize = false;
        AccessibleRole = AccessibleRole.ComboBox;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        listViewport.SetContent(list);
        host = new ToolStripControlHost(listViewport) { AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty };
        popup.Items.Add(host);
        list.BackColor = popup.BackColor = EspressoTheme.Surface;
        list.ForeColor = EspressoTheme.Text;
        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using var brush = new SolidBrush(selected ? EspressoTheme.Selection : EspressoTheme.Surface);
            e.Graphics.FillRectangle(brush, e.Bounds);
            TextRenderer.DrawText(e.Graphics, Convert.ToString(list.Items[e.Index], CultureInfo.CurrentCulture), Font,
                Rectangle.Inflate(e.Bounds, -6, 0), EspressoTheme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
        };
        list.SelectedIndexChanged += (_, _) =>
        {
            Text = list.SelectedItem?.ToString() ?? "";
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty); Invalidate();
            if (popup.Visible && SelectedIndex >= 0) listViewport.EnsureVisible(new Rectangle(0, SelectedIndex * list.ItemHeight, list.Width, list.ItemHeight));
        };
        list.MouseWheel += (_, e) =>
        {
            listViewport.ScrollBy(-Math.Sign(e.Delta) * list.ItemHeight * 3);
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
        };
        list.MouseUp += (_, e) => { if (list.IndexFromPoint(e.Location) >= 0) { popup.Close(); Focus(); } };
        list.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Enter or Keys.Escape)) return;
            if (e.KeyCode == Keys.Escape) SelectedIndex = previousSelection;
            popup.Close(); Focus(); e.SuppressKeyPress = true;
        };
    }
    public override Size GetPreferredSize(Size proposedSize)
    {
        int textWidth = list.Items.Cast<object>().Select(item => TextRenderer.MeasureText(item.ToString(), Font).Width).DefaultIfEmpty(0).Max();
        return new(Math.Max(Width, textWidth + LogicalToDeviceUnits(40)), Math.Max(Font.Height + LogicalToDeviceUnits(14), LogicalToDeviceUnits(34)));
    }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); var size = GetPreferredSize(Size.Empty); Size = size; }
    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (popup.Visible) { popup.Close(); return; }
        previousSelection = SelectedIndex;
        // Takvim içindeki ay listesi aynı popup zincirine ait olmalı; bağımsız
        // bir dropdown açmak WinForms'un üst takvimi otomatik kapatmasına yol açar.
        ToolStripDropDown? owner = null;
        for (Control? parent = Parent; parent is not null; parent = parent.Parent)
            if (parent is ToolStripDropDown dropDown) { owner = dropDown; break; }
        popup.OwnerItem = owner?.Items.OfType<ToolStripControlHost>().FirstOrDefault(item => item.Control.Contains(this));
        list.Font = Font;
        list.ItemHeight = Math.Max(Font.Height + LogicalToDeviceUnits(12), LogicalToDeviceUnits(32));
        int height = Math.Min(Math.Max(1, Math.Min(8, Items.Count)) * list.ItemHeight + 2, Screen.FromControl(this).WorkingArea.Height / 2);
        popup.Size = host.Size = new Size(Width, height);
        popup.Show(this, new Point(0, Height)); list.Focus();
        listViewport.EnsureVisible(new Rectangle(0, Math.Max(0, SelectedIndex) * list.ItemHeight, list.Width, list.ItemHeight));
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.F4 or (Keys.Alt | Keys.Down)) { OnClick(EventArgs.Empty); return true; }
        if (keyData is Keys.Down or Keys.Up or Keys.Home or Keys.End && Items.Count > 0)
        {
            SelectedIndex = keyData == Keys.Home ? 0 : keyData == Keys.End ? Items.Count - 1
                : Math.Clamp(SelectedIndex + (keyData == Keys.Down ? 1 : -1), 0, Items.Count - 1);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(!Enabled ? EspressoTheme.Background : hovered ? EspressoTheme.Hover : EspressoTheme.Surface);
        using var pen = new Pen(Focused ? EspressoTheme.Copper : EspressoTheme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        int arrow = LogicalToDeviceUnits(24);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(8, 0, Math.Max(1, Width - arrow - 10), Height),
            Enabled ? EspressoTheme.Text : EspressoTheme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, "▾", Font, new Rectangle(Width - arrow, 0, arrow, Height),
            Enabled ? EspressoTheme.Copper : EspressoTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (char.IsControl(e.KeyChar)) return;
        long now = Environment.TickCount64;
        search = now - lastTyped > 1000 ? e.KeyChar.ToString() : search + e.KeyChar;
        lastTyped = now;
        for (int i = 0; i < Items.Count; i++)
            if (Items[i].ToString()?.StartsWith(search, StringComparison.CurrentCultureIgnoreCase) == true)
            { SelectedIndex = i; break; }
        e.Handled = true;
    }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if (!Enabled) popup.Close(); Invalidate(); }
    protected override void Dispose(bool disposing) { if (disposing) popup.Dispose(); base.Dispose(disposing); }

    // Tüm seçenekler gerçek boylarında çizilir; görünür bölümü ortak koyu
    // viewport kaydırır. Böylece uzun listede native beyaz scrollbar oluşmaz.
    private sealed class OptionList : ListBox
    {
        public override Size GetPreferredSize(Size proposedSize) => new(Math.Max(1, proposedSize.Width), Math.Max(1, Items.Count) * ItemHeight + 2);
    }
}

// Native sayı doğrulaması, kültür, ValueChanged ve klavye artırma korunur.
internal sealed class EspressoNumericUpDown : UserControl
{
    private readonly EspressoNumericEditor edit = new();
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal decimal Value { get => edit.Value; set => edit.Value = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal decimal Maximum { get => edit.Maximum; set => edit.Maximum = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal decimal Minimum { get => edit.Minimum; set => edit.Minimum = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal decimal Increment { get => edit.Increment; set => edit.Increment = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int DecimalPlaces { get => edit.DecimalPlaces; set => edit.DecimalPlaces = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool ThousandsSeparator { get => edit.ThousandsSeparator; set => edit.ThousandsSeparator = value; }
    internal event EventHandler? ValueChanged;
    internal void UpButton() => edit.UpButton();
    internal void DownButton() => edit.DownButton();
    internal EspressoNumericUpDown()
    {
        BackColor = EspressoTheme.Surface; ForeColor = EspressoTheme.Text;
        TabStop = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Controls.Add(edit); Height = 34;
        edit.ValueChanged += (_, _) => ValueChanged?.Invoke(this, EventArgs.Empty);
        edit.Enter += (_, _) => Invalidate(); edit.Leave += (_, _) => Invalidate();
    }
    public override Size GetPreferredSize(Size proposedSize) => new(Width, Math.Max(Font.Height + LogicalToDeviceUnits(14), LogicalToDeviceUnits(34)));
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Height = GetPreferredSize(Size.Empty).Height; }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (edit is not null) edit.SetBounds(LogicalToDeviceUnits(6), Math.Max(2, (Height - edit.PreferredHeight) / 2),
            Math.Max(1, Width - LogicalToDeviceUnits(38)), edit.PreferredHeight);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        using var pen = new Pen(ContainsFocus ? EspressoTheme.Copper : EspressoTheme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        var area = new Rectangle(Width - LogicalToDeviceUnits(26), 1, LogicalToDeviceUnits(25), Height - 2);
        e.Graphics.DrawLine(pen, area.Left, 0, area.Left, Height);
        TextRenderer.DrawText(e.Graphics, "▴", Font, new Rectangle(area.X, 0, area.Width, Height / 2 + 1), Enabled ? EspressoTheme.Copper : EspressoTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(e.Graphics, "▾", Font, new Rectangle(area.X, Height / 2, area.Width, Height / 2), Enabled ? EspressoTheme.Copper : EspressoTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (Enabled && e.Button == MouseButtons.Left && e.X >= Width - LogicalToDeviceUnits(26))
        { edit.Focus(); if (e.Y < Height / 2) UpButton(); else DownButton(); }
    }
    protected override void OnEnter(EventArgs e) { base.OnEnter(e); Invalidate(); }
    protected override void OnLeave(EventArgs e) { base.OnLeave(e); Invalidate(); }
}

internal sealed class EspressoNumericEditor : NumericUpDown
{
    internal EspressoNumericEditor() { BorderStyle = BorderStyle.None; BackColor = EspressoTheme.Surface; ForeColor = EspressoTheme.Text; }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        foreach (Control child in Controls)
            if (child is TextBox text)
            {
                text.BorderStyle = BorderStyle.None; text.BackColor = BackColor; text.ForeColor = ForeColor;
                text.SetBounds(0, 0, Math.Max(1, Width), text.PreferredHeight);
            }
            else child.Visible = false;
    }
}

// Tarih salt okunur gösterilir; klavyeyle gün/ay değiştirilebilir ve gerçek bir
// yönetilen takvim açılır. Native MonthCalendar tema rengiyle sınırlı değildir.
internal sealed class EspressoDatePicker : Button
{
    private DateTime value = DateTime.Today;
    private readonly ToolStripDropDown popup = new() { Padding = Padding.Empty };
    internal DateTime MinDate => new(1753, 1, 1);
    internal DateTime MaxDate => new(9998, 12, 31);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal DateTime Value
    {
        get => value;
        set
        {
            if (value < MinDate || value > MaxDate) throw new ArgumentOutOfRangeException(nameof(value));
            this.value = value; Text = value.ToShortDateString(); Invalidate();
        }
    }
    internal EspressoDatePicker() { AccessibleRole = AccessibleRole.DropList; Value = value; AutoSize = false; }
    public override Size GetPreferredSize(Size proposedSize) => new(Width, Math.Max(Font.Height + LogicalToDeviceUnits(14), LogicalToDeviceUnits(34)));
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Height = GetPreferredSize(Size.Empty).Height; }
    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (popup.Visible) { popup.Close(); return; }
        // Eski popup içeriği yeniden açılmadan önce kapatılıp dispose edilir.
        foreach (ToolStripItem old in popup.Items.Cast<ToolStripItem>().ToArray()) { popup.Items.Remove(old); old.Dispose(); }
        var calendar = new EspressoCalendar(Value.Date, MinDate, MaxDate, chosen => { Value = chosen; popup.Close(); Focus(); }) { Font = Font };
        var host = new ToolStripControlHost(calendar) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = calendar.Size };
        popup.Items.Add(host); popup.BackColor = EspressoTheme.Surface;
        popup.Show(this, new Point(0, Height)); calendar.FocusDay();
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.F4 or (Keys.Alt | Keys.Down)) { OnClick(EventArgs.Empty); return true; }
        DateTime next = Value;
        if (keyData == Keys.Up && Value.Date < MaxDate) next = Value.AddDays(1);
        else if (keyData == Keys.Down && Value.Date > MinDate) next = Value.AddDays(-1);
        else return base.ProcessCmdKey(ref msg, keyData);
        Value = next; return true;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Enabled ? EspressoTheme.Surface : EspressoTheme.Background);
        using var pen = new Pen(Focused ? EspressoTheme.Copper : EspressoTheme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(6, 0, Width - LogicalToDeviceUnits(28), Height), Enabled ? EspressoTheme.Text : EspressoTheme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, "▾", Font, new Rectangle(Width - LogicalToDeviceUnits(26), 0, LogicalToDeviceUnits(24), Height), Enabled ? EspressoTheme.Copper : EspressoTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if (!Enabled) popup.Close(); }
    protected override void Dispose(bool disposing) { if (disposing) popup.Dispose(); base.Dispose(disposing); }
}

internal sealed class EspressoCalendar : UserControl
{
    private DateTime selected;
    private DateTime month;
    private readonly DateTime minimum, maximum;
    private readonly Action<DateTime> choose;
    private readonly TableLayoutPanel days = new() { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 7 };
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
    private readonly EspressoComboBox months = new() { Dock = DockStyle.Fill };
    private readonly EspressoNumericUpDown year = new() { Dock = DockStyle.Fill };
    private bool updating;
    internal EspressoCalendar(DateTime selected, DateTime minimum, DateTime maximum, Action<DateTime> choose)
    {
        this.selected = selected; month = new(selected.Year, selected.Month, 1);
        this.minimum = minimum; this.maximum = maximum; this.choose = choose;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 10);
        Size = new Size(350, 335); Padding = new Padding(10);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        months.Items.AddRange(CultureInfo.CurrentCulture.DateTimeFormat.MonthNames.Take(12).Cast<object>().ToArray());
        year.Minimum = minimum.Year; year.Maximum = maximum.Year;
        header.Controls.Add(months, 0, 0); header.Controls.Add(year, 1, 0);
        months.SelectedIndexChanged += (_, _) => ChangeMonth(); year.ValueChanged += (_, _) => ChangeMonth();
        for (int col = 0; col < 7; col++) days.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 7));
        for (int row = 0; row < 7; row++) days.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 7));
        var today = new EspressoButton { Text = "Bugün", Dock = DockStyle.Fill, Margin = Padding.Empty };
        today.Click += (_, _) => choose(DateTime.Today < minimum ? minimum : DateTime.Today > maximum ? maximum : DateTime.Today);
        layout.Controls.Add(header, 0, 0); layout.Controls.Add(days, 0, 1); layout.Controls.Add(today, 0, 2);
        Controls.Add(layout); ResizeForFont(); Render(); EspressoTheme.Apply(this);
    }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); ResizeForFont(); }
    private void ResizeForFont()
    {
        if (layout is null || layout.RowStyles.Count != 3) return;
        int row = Math.Max(LogicalToDeviceUnits(34), Font.Height + LogicalToDeviceUnits(16));
        int column = TextRenderer.MeasureText("88", Font).Width + LogicalToDeviceUnits(24);
        layout.RowStyles[0].Height = row + LogicalToDeviceUnits(4);
        layout.RowStyles[2].Height = row;
        Size = new Size(Math.Max(LogicalToDeviceUnits(350), column * 7 + Padding.Horizontal), row * 9 + Padding.Vertical + LogicalToDeviceUnits(4));
    }
    private void ChangeMonth()
    {
        if (updating || months.SelectedIndex < 0) return;
        month = new((int)year.Value, months.SelectedIndex + 1, 1); Render();
    }
    private void Render()
    {
        updating = true;
        months.SelectedIndex = month.Month - 1; year.Value = month.Year;
        updating = false;
        days.SuspendLayout();
        foreach (Control old in days.Controls.Cast<Control>().ToArray()) { days.Controls.Remove(old); old.Dispose(); }
        var format = CultureInfo.CurrentCulture.DateTimeFormat;
        int start = (int)format.FirstDayOfWeek;
        for (int i = 0; i < 7; i++) days.Controls.Add(new Label { Text = format.AbbreviatedDayNames[(start + i) % 7], Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = EspressoTheme.Muted, BackColor = EspressoTheme.Surface }, i, 0);
        int offset = ((int)month.DayOfWeek - start + 7) % 7;
        for (int cell = 0; cell < 42; cell++)
        {
            int day = cell - offset + 1;
            if (day < 1 || day > DateTime.DaysInMonth(month.Year, month.Month)) continue;
            var date = new DateTime(month.Year, month.Month, day);
            var button = new EspressoButton { Text = day.ToString(CultureInfo.CurrentCulture), Dock = DockStyle.Fill, Margin = new Padding(1), Padding = Padding.Empty, Enabled = date >= minimum && date <= maximum, Tag = date, AccessibleName = date.ToLongDateString() };
            EspressoTheme.StyleButton(button, date == selected); button.Padding = Padding.Empty;
            button.Click += (_, _) => choose(date);
            days.Controls.Add(button, cell % 7, cell / 7 + 1);
        }
        days.ResumeLayout();
    }
    internal void FocusDay() => days.Controls.Cast<Control>().FirstOrDefault(c => c.Tag is DateTime d && d == selected)?.Focus();
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (days.ContainsFocus && keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown)
        {
            try
            {
                var next = keyData is Keys.PageUp or Keys.PageDown ? selected.AddMonths(keyData == Keys.PageUp ? -1 : 1)
                    : selected.AddDays(keyData == Keys.Left ? -1 : keyData == Keys.Right ? 1 : keyData == Keys.Up ? -7 : 7);
                if (next >= minimum && next <= maximum) { selected = next; month = new(next.Year, next.Month, 1); Render(); FocusDay(); }
            }
            catch (ArgumentOutOfRangeException) { }
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
