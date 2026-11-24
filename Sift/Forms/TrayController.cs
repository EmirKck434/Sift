using Sift.Models;

namespace Sift.Forms;

public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu;
    private readonly ToolStripMenuItem open = new(UiText.Open), toggle = new(UiText.Resume), exit = new(UiText.Exit);
    public bool IsAvailable { get; private set; }
    private bool disposed;
    public event Action? OpenRequested;
    public event Action? ToggleRequested;
    public event Action? ExitRequested;
    public event Action? RefreshRequested;
    public TrayController(Icon applicationIcon)
    {
        menu = new ContextMenuStrip { BackColor = EspressoTheme.Surface, ForeColor = EspressoTheme.Text, Renderer = new EspressoMenuRenderer() };
        menu.Items.AddRange([open, toggle, new ToolStripSeparator(), exit]);
        menu.Opening += (_, _) => RefreshRequested?.Invoke();
        icon = new NotifyIcon { Icon = applicationIcon, Text = "Sift — Auto Organize off", ContextMenuStrip = menu };
        icon.DoubleClick += (_, _) => OpenRequested?.Invoke();
        open.Click += (_, _) => OpenRequested?.Invoke(); toggle.Click += (_, _) => ToggleRequested?.Invoke(); exit.Click += (_, _) => ExitRequested?.Invoke();
    }
    public bool TryShow()
    {
        if (!Environment.UserInteractive) return false;
        try { icon.Visible = true; IsAvailable = icon.Visible; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
        { IsAvailable = false; }
        return IsAvailable;
    }
    public void Update(AutomaticProgress progress, bool canResume, bool hasFolder, bool busy, bool closing, bool preparing = false)
    {
        bool running = progress.State is AutomaticState.Starting or AutomaticState.Watching or AutomaticState.Stopping;
        toggle.Text = preparing ? "Stop Auto Organize" : running ? "Pause Auto Organize" : canResume ? "Resume Auto Organize" : "Auto Organize — Confirm to Start";
        toggle.Enabled = !closing && !busy && hasFolder && (preparing || progress.State is not (AutomaticState.Starting or AutomaticState.Stopping));
        exit.Enabled = !closing;
        icon.Text = closing ? "Sift — Waiting to exit safely" : progress.State switch
        {
            AutomaticState.Watching => "Sift — Monitoring active",
            AutomaticState.Starting => "Sift — Preparing initial inventory",
            AutomaticState.Stopping => "Sift — Stopping monitoring",
            AutomaticState.Faulted => "Sift — Monitoring stopped after an error",
            _ => canResume ? "Sift — Monitoring paused" : "Sift — Auto Organize off"
        };
    }
    public bool Notify(string title, string text, bool warning = false)
    {
        if (!IsAvailable) return false;
        try { icon.ShowBalloonTip(6000, title, text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info); return true; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException) { return false; }
    }
    public void Dispose() { if (disposed) return; disposed = true; IsAvailable = false; icon.Visible = false; icon.Dispose(); menu.Dispose(); }
    private sealed class EspressoMenuRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(EspressoTheme.Surface); }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { using var fill = new SolidBrush(EspressoTheme.Surface); e.Graphics.FillRectangle(fill, e.AffectedBounds); }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        { if (e.Item.Selected) { using var fill = new SolidBrush(EspressoTheme.Hover); e.Graphics.FillRectangle(fill, new Rectangle(Point.Empty, e.Item.Size)); } }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        { e.TextColor = !e.Item.Enabled ? EspressoTheme.Muted : e.Item.Selected ? EspressoTheme.Copper : EspressoTheme.Text; base.OnRenderItemText(e); }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { using var pen = new Pen(EspressoTheme.Border); e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1); }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        { using var pen = new Pen(EspressoTheme.Border); e.Graphics.DrawLine(pen, 6, e.Item.Height / 2, e.Item.Width - 6, e.Item.Height / 2); }
    }
}
