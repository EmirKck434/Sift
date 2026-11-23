namespace Sift.Forms;

// App-owned messages use English buttons regardless of the Windows display language.
// Native folder pickers remain Windows-owned dialogs.
internal static class AppDialog
{
    internal static DialogResult Show(string message, string title,
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
        => Show(null, message, title, buttons, icon, defaultButton);

    internal static DialogResult Show(IWin32Window? owner, string message, string title,
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
    {
        // Only these variants are used by Sift; reject unsupported variants rather than
        // accidentally returning a permissive result from an incomplete dialog.
        if (buttons is not (MessageBoxButtons.OK or MessageBoxButtons.YesNo))
            throw new ArgumentOutOfRangeException(nameof(buttons));

        using var dialog = new Form
        {
            Text = title, StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Font, Font = new Font("Segoe UI", 10F),
            ClientSize = new Size(640, 420), MinimumSize = new Size(420, 260),
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            BackColor = EspressoTheme.Background, ForeColor = EspressoTheme.Text
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(20),
            BackColor = EspressoTheme.Background
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var viewport = new EspressoScrollViewport();
        var text = new Label
        {
            Text = message, AutoSize = true, Dock = DockStyle.Top,
            ForeColor = EspressoTheme.Text, BackColor = EspressoTheme.Background,
            Margin = new Padding(0, 0, 0, 12), UseMnemonic = false
        };
        text.AccessibleName = icon is MessageBoxIcon.Warning ? "Warning" : icon is MessageBoxIcon.Error ? "Error" : title;
        viewport.SetContent(text);
        var actions = new FlowLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 12, 0, 0), BackColor = EspressoTheme.Background
        };
        var dismiss = new EspressoButton
        {
            Text = buttons == MessageBoxButtons.YesNo ? UiText.No : UiText.Ok, AutoSize = true,
            DialogResult = buttons == MessageBoxButtons.YesNo ? DialogResult.No : DialogResult.OK
        };
        actions.Controls.Add(dismiss);
        Button accept = dismiss;
        if (buttons == MessageBoxButtons.YesNo)
        {
            accept = new EspressoButton { Text = UiText.Yes, AutoSize = true, DialogResult = DialogResult.Yes };
            actions.Controls.Add(accept);
        }
        layout.Controls.Add(viewport, 0, 0); layout.Controls.Add(actions, 0, 1);
        dialog.Controls.Add(layout);
        EspressoTheme.Apply(dialog);
        EspressoTheme.StyleButton(accept, primary: true);
        dialog.AcceptButton = defaultButton == MessageBoxDefaultButton.Button2 ? dismiss : accept;
        dialog.CancelButton = dismiss;
        dialog.Shown += (_, _) => ((Control)dialog.AcceptButton!).Focus();
        dialog.FormClosing += (_, _) =>
        {
            if (dialog.DialogResult == DialogResult.None)
                dialog.DialogResult = buttons == MessageBoxButtons.YesNo ? DialogResult.No : DialogResult.OK;
        };
        return owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
    }
}
