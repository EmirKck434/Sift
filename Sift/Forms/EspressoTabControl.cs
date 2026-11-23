namespace Sift.Forms;

// Yerel seçim ve Selecting iptali korunur. Başlık/çerçeve görünür alanın dışında
// kırpılır; gezinme standart Button kontrolleriyle sunulur.
internal sealed class EspressoTabControl : TabControl
{
    internal Control CreateHost(bool sidebar = false) => new NavigationHost(this, sidebar);

    private sealed class NavigationHost : UserControl
    {
        private readonly EspressoTabControl tabs;
        private readonly Panel viewport;
        private readonly Panel navigation;
        private readonly bool sidebar;
        private readonly List<EspressoButton> buttons = [];
        private bool arranging;

        internal NavigationHost(EspressoTabControl tabs, bool sidebar)
        {
            this.tabs = tabs;
            this.sidebar = sidebar;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            BackColor = sidebar ? EspressoTheme.Background : EspressoTheme.Surface;
            viewport = new Panel { BackColor = BackColor, Margin = Padding.Empty };
            navigation = new Panel { BackColor = sidebar ? EspressoTheme.Sidebar : EspressoTheme.Surface };
            Controls.Add(viewport);
            Controls.Add(navigation);
            tabs.Dock = DockStyle.None;
            viewport.Controls.Add(tabs);
            if (sidebar)
            {
                var brand = new Label
                {
                    Text = "Sift", Font = new Font("Segoe UI", 20, FontStyle.Bold),
                    ForeColor = EspressoTheme.Text, BackColor = EspressoTheme.Sidebar,
                    TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(46, 0, 0, 0), Dock = DockStyle.Top, Height = 80
                };
                brand.Paint += (_, e) => EspressoLayout.DrawGlyph(e.Graphics,
                    new Rectangle(LogicalToDeviceUnits(18), LogicalToDeviceUnits(28), LogicalToDeviceUnits(24), LogicalToDeviceUnits(24)), "layers", EspressoTheme.Copper);
                navigation.Controls.Add(brand);
            }
            for (int i = 0; i < tabs.TabCount; i++)
            {
                int index = i;
                var page = tabs.TabPages[i];
                var button = new EspressoButton
                {
                    Text = page.Text, AccessibleName = page.Text, IsNavigation = true,
                    Glyph = sidebar ? i switch { 0 => "folder", 1 => "filter", 2 => "eye", 3 => "automatic", _ => "settings" } : null,
                    TabIndex = i, UseVisualStyleBackColor = false
                };
                button.Click += (_, _) => { if (page.Enabled) tabs.SelectedIndex = index; };
                page.TextChanged += (_, _) => { button.Text = page.Text; button.AccessibleName = page.Text; };
                page.EnabledChanged += (_, _) => RefreshSelection();
                buttons.Add(button);
                navigation.Controls.Add(button);
            }
            tabs.SelectedIndexChanged += (_, _) => RefreshSelection();
            tabs.HandleCreated += (_, _) => PerformLayout();
            navigation.Paint += (_, e) =>
            {
                if (!sidebar) return;
                using var pen = new Pen(EspressoTheme.Border);
                int inset = LogicalToDeviceUnits(20);
                e.Graphics.DrawLine(pen, inset, LogicalToDeviceUnits(80), navigation.Width - inset, LogicalToDeviceUnits(80));
            };
            RefreshSelection();
        }

        private void RefreshSelection()
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                buttons[i].IsSelected = tabs.SelectedIndex == i;
                buttons[i].Enabled = tabs.TabPages[i].Enabled;
                buttons[i].Invalidate();
            }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (arranging || viewport is null || navigation is null) return;
            arranging = true;
            try
            {
                int bar = LogicalToDeviceUnits(sidebar ? 212 : 46);
                if (sidebar)
                {
                    navigation.SetBounds(0, 0, bar, ClientSize.Height);
                    viewport.SetBounds(bar, 0, Math.Max(0, ClientSize.Width - bar), ClientSize.Height);
                }
                else
                {
                    navigation.SetBounds(0, 0, ClientSize.Width, bar);
                    viewport.SetBounds(0, bar, ClientSize.Width, Math.Max(0, ClientSize.Height - bar));
                }
                int gap = LogicalToDeviceUnits(sidebar ? 12 : 4);
                int top = LogicalToDeviceUnits(sidebar ? 100 : 4);
                int height = LogicalToDeviceUnits(sidebar ? 46 : 38);
                for (int i = 0; i < buttons.Count; i++)
                {
                    if (sidebar) buttons[i].SetBounds(gap, top + i * LogicalToDeviceUnits(54), bar - gap * 2, height);
                    else
                    {
                        int width = Math.Max(1, (navigation.Width - gap * 2) / Math.Max(1, buttons.Count));
                        buttons[i].SetBounds(gap + i * width, top, Math.Max(1, width - gap), height);
                    }
                }
                var display = tabs.DisplayRectangle;
                int extraWidth = tabs.Width - display.Width;
                int extraHeight = tabs.Height - display.Height;
                tabs.SetBounds(-display.Left, -display.Top,
                    Math.Max(1, viewport.Width + extraWidth), Math.Max(1, viewport.Height + extraHeight));
            }
            finally { arranging = false; }
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            PerformLayout();
        }
    }
}
