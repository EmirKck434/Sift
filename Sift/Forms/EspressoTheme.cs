using System.Runtime.CompilerServices;

namespace Sift.Forms;

// Yalnızca görünüm: olaylar, veri bağlama ve kontrolün etkinliği burada değiştirilmez.
internal static class EspressoTheme
{
    private sealed class ButtonRole { internal bool Primary; }
    private static readonly ConditionalWeakTable<Button, ButtonRole> ButtonRoles = new();
    internal static readonly Color Background = Color.FromArgb(0x21, 0x1C, 0x1A);
    internal static readonly Color Sidebar = Color.FromArgb(0x19, 0x15, 0x13);
    internal static readonly Color Surface = Color.FromArgb(0x30, 0x28, 0x24);
    internal static readonly Color Border = Color.FromArgb(0x49, 0x3B, 0x34);
    internal static readonly Color Copper = Color.FromArgb(0xD9, 0x94, 0x6C);
    internal static readonly Color Text = Color.FromArgb(0xF3, 0xEA, 0xE2);
    internal static readonly Color Muted = Color.FromArgb(0xB5, 0xA3, 0x9A);
    internal static readonly Color Hover = Color.FromArgb(0x40, 0x33, 0x2D);
    internal static readonly Color Selection = Color.FromArgb(0x63, 0x45, 0x35);
    internal static readonly Color Error = Color.FromArgb(0xF2, 0xA0, 0x94);
    internal static readonly Color Warning = Color.FromArgb(0xE3, 0xBC, 0x89);

    internal static void Apply(Control root) => Apply(root, Background);

    private static void Apply(Control root, Color inheritedBackground)
    {
        Color background = root is Form ? Background : root is EspressoCard || root.BackColor == Surface ? Surface
            : root.BackColor == Sidebar ? Sidebar : inheritedBackground;
        // TabControl.BackColor ataması etkisizdir; getter SystemColors.Control döndürür.
        // Bu yerel rengi TabPage'e ve onu dolduran panellere taşımamak için tema
        // rengini açıkça aktar. Sekme başlığı/çerçevesi NavigationHost'ta kırpılır.
        if (root is TabPage page) page.UseVisualStyleBackColor = false;
        if (root is not TabControl) root.BackColor = background;
        if (root.ForeColor != Muted && root.ForeColor != Error && root.ForeColor != Warning)
            root.ForeColor = Text;
        switch (root)
        {
            case HelpIcon:
                root.ForeColor = Muted;
                break;
            case Button button:
                StyleButton(button, ButtonRoles.GetValue(button, static _ => new ButtonRole()).Primary);
                break;
            case TextBox box:
                box.BackColor = Surface;
                box.BorderStyle = BorderStyle.FixedSingle;
                break;
            case ComboBox combo:
                combo.BackColor = Surface;
                combo.FlatStyle = FlatStyle.Flat;
                break;
            case NumericUpDown number:
                number.BackColor = Surface;
                number.BorderStyle = number is EspressoNumericEditor ? BorderStyle.None : BorderStyle.FixedSingle;
                return; // Native edit alanının kenarlığını tekrar ekleme.
            case DateTimePicker picker:
                picker.CalendarMonthBackground = Surface;
                picker.CalendarForeColor = Text;
                picker.CalendarTitleBackColor = Sidebar;
                picker.CalendarTitleForeColor = Text;
                break;
            case CheckBox check:
                check.FlatStyle = FlatStyle.Flat;
                break;
            case DataGridView grid:
                StyleGrid(grid);
                return; // İç kaydırma çubuklarının yerel davranışını koru.
        }
        Color childBackground = root is TabControl ? background : root.BackColor;
        foreach (Control child in root.Controls.Cast<Control>().ToArray()) Apply(child, childBackground);
    }

    internal static void StyleButton(Button button, bool primary = false)
    {
        ButtonRoles.GetValue(button, static _ => new ButtonRole()).Primary = primary;
        button.UseVisualStyleBackColor = false;
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = primary ? Copper : Surface;
        button.ForeColor = primary ? Sidebar : Text;
        button.FlatAppearance.BorderColor = primary ? Copper : Border;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(232, 174, 138) : Hover;
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(191, 125, 88) : Selection;
        button.Padding = new Padding(8, 2, 8, 2);
        // Standart Button odak dikdörtgeni ve Enter/Space davranışı korunur.
    }

    private static void StyleGrid(DataGridView grid)
    {
        if (grid.AutoSizeColumnsMode != DataGridViewAutoSizeColumnsMode.Fill)
        {
            foreach (DataGridViewColumn column in grid.Columns)
            {
                column.FillWeight = Math.Max(1, column.Width);
                column.MinimumWidth = Math.Max(80, column.MinimumWidth);
            }
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        }
        grid.BackgroundColor = Surface;
        grid.BorderStyle = BorderStyle.None;
        grid.GridColor = Border;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.ColumnHeadersHeight = Math.Max(38, grid.ColumnHeadersHeight);
        var header = grid.ColumnHeadersDefaultCellStyle;
        header.BackColor = Surface;
        header.ForeColor = Text;
        header.SelectionBackColor = Hover;
        header.SelectionForeColor = Copper;
        header.WrapMode = DataGridViewTriState.False;
        var cell = grid.DefaultCellStyle;
        cell.BackColor = Surface;
        cell.ForeColor = Text;
        cell.SelectionBackColor = Selection;
        cell.SelectionForeColor = Text;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Surface;
        foreach (DataGridViewColumn column in grid.Columns)
        {
            column.MinimumWidth = Math.Max(column.MinimumWidth, TextRenderer.MeasureText(column.HeaderText, grid.Font).Width + grid.LogicalToDeviceUnits(22));
            column.DefaultCellStyle.ForeColor = column.DataPropertyName is "Name" or "FileName" ? Text : Muted;
        }
        grid.RowTemplate.Height = Math.Max(32, grid.RowTemplate.Height);
        AttachGridScrollbars(grid);
        if (!GridPaintInstalled.TryGetValue(grid, out _))
        {
            GridPaintInstalled.Add(grid, new object());
            grid.CellPainting += (_, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex] is not DataGridViewCheckBoxColumn) return;
                e.PaintBackground(e.ClipBounds, true);
                int size = grid.LogicalToDeviceUnits(21);
                var box = new Rectangle(e.CellBounds.X + (e.CellBounds.Width - size) / 2, e.CellBounds.Y + (e.CellBounds.Height - size) / 2, size, size);
                EspressoCheckBox.DrawBox(e.Graphics!, box, e.Value is true ? CheckState.Checked : CheckState.Unchecked, grid.Enabled, grid.CurrentCell?.RowIndex == e.RowIndex && grid.CurrentCell.ColumnIndex == e.ColumnIndex && grid.Focused);
                e.Handled = true;
            };
        }
    }

    private static readonly ConditionalWeakTable<DataGridView, object> GridPaintInstalled = new();

    private static void AttachGridScrollbars(DataGridView grid)
    {
        if (grid.Parent is null or EspressoGridHost) return;
        var parent = grid.Parent;
        int index = parent.Controls.GetChildIndex(grid);
        var position = parent is TableLayoutPanel table ? table.GetPositionFromControl(grid) : default;
        int columns = parent is TableLayoutPanel t ? t.GetColumnSpan(grid) : 1;
        int rows = parent is TableLayoutPanel r ? r.GetRowSpan(grid) : 1;
        var bounds = grid.Bounds;
        parent.SuspendLayout();
        parent.Controls.Remove(grid);
        var host = new EspressoGridHost(grid) { Bounds = bounds, TabIndex = grid.TabIndex };
        if (parent is TableLayoutPanel layout)
        {
            layout.Controls.Add(host, position.Column, position.Row);
            layout.SetColumnSpan(host, columns); layout.SetRowSpan(host, rows);
        }
        else parent.Controls.Add(host);
        parent.Controls.SetChildIndex(host, index);
        parent.ResumeLayout(true);
    }
}
