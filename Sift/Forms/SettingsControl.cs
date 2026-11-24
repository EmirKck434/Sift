using Sift.Services;

namespace Sift.Forms;

public sealed class SettingsControl : UserControl
{
    private readonly AppSettingsService settings;
    private readonly EspressoCheckBox closeToTray = new() { Text = "Keep Sift running in the system tray when the window closes" };
    private readonly EspressoCheckBox startup = new() { Text = "Start Sift when I sign in to Windows" };
    private readonly EspressoCheckBox hidden = new() { Text = "Start in the system tray at Windows sign-in" };
    private readonly Label status = new() { AutoSize = true, Dock = DockStyle.Top, ForeColor = EspressoTheme.Muted };
    private readonly Button save = new EspressoButton { Text = UiText.SaveSettings, AutoSize = true };
    private bool saving;
    public SettingsControl(AppSettingsService settings, Action? exit = null)
    {
        this.settings = settings; Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(EspressoLayout.Header(UiText.Settings, "Manage background and Windows startup preferences."), 0, 0);
        var card = new EspressoCard { Dock = DockStyle.Fill };
        var viewport = new EspressoScrollViewport();
        var content = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, RowCount = 8 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.Controls.Add(closeToTray, 0, 0);
        content.Controls.Add(Hint("Closing the window hides Sift while active monitoring continues. To quit, select Exit Sift here or in the tray menu."), 0, 1);
        content.Controls.Add(startup, 0, 2);
        content.Controls.Add(hidden, 0, 3);
        content.Controls.Add(Hint("Starting with Windows does not start monitoring. Auto Organize is off at each launch; select Start and confirm to enable it."), 0, 4);
        content.Controls.Add(Hint("If Sift moves, its startup entry is not repaired automatically. Review your preference and save again. Unrelated entries are never overwritten."), 0, 5);
        content.Controls.Add(new Label
        {
            Text = UiText.AboutSift, AutoSize = true, Dock = DockStyle.Top,
            Font = new Font(Font, FontStyle.Bold), ForeColor = EspressoTheme.Text,
            Margin = new Padding(0, 6, 0, 6)
        }, 0, 6);
        content.Controls.Add(Hint(AppVersion.Display), 0, 7);
        content.Layout += (_, _) =>
        {
            foreach (var label in content.Controls.OfType<Label>()) label.MaximumSize = new Size(Math.Max(1, content.Width - label.Margin.Horizontal), 0);
            foreach (var box in content.Controls.OfType<CheckBox>()) box.MaximumSize = new Size(Math.Max(1, content.Width - box.Margin.Horizontal), 0);
        };
        viewport.SetContent(content); card.Controls.Add(viewport); layout.Controls.Add(card, 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        var quit = new EspressoButton { Text = UiText.Exit, AutoSize = true, Enabled = exit is not null };
        quit.Click += (_, _) => exit?.Invoke(); actions.Controls.AddRange([save, quit]);
        layout.Controls.Add(actions, 0, 2); layout.Controls.Add(status, 0, 3); Controls.Add(layout);
        closeToTray.CheckedChanged += (_, _) => UpdateHidden(); startup.CheckedChanged += (_, _) => UpdateHidden();
        save.Click += async (_, _) => await SaveAsync();
        settings.Changed += OnSettingsChanged;
        settings.AttachOwnerContext(SynchronizationContext.Current);
        EspressoTheme.Apply(this); EspressoTheme.StyleButton(save, primary: true); Render();
    }
    private static Label Hint(string text) => new() { Text = text, Dock = DockStyle.Top, AutoSize = true, ForeColor = EspressoTheme.Muted, Margin = new Padding(0, 2, 0, 18) };
    private async Task SaveAsync()
    {
        if (saving || settings.IsWriting || settings.IsReadOnly) return;
        saving = true; SetBusy(true); status.ForeColor = EspressoTheme.Muted; status.Text = "Saving settings… Please wait.";
        bool saved = false;
        try
        {
            var result = await settings.SavePreferencesAsync(closeToTray.Checked, startup.Checked, hidden.Checked);
            saved = result.Succeeded;
            // StartupStatus reads the registry; keep that blocking check out of the UI save path.
            status.Text = result.Succeeded ? "Preferences saved." : result.Message ?? "Settings could not be saved.";
            status.ForeColor = result.Succeeded ? EspressoTheme.Muted : EspressoTheme.Error;
        }
        finally { saving = false; SetBusy(false); if (saved || settings.IsReadOnly) Render(); else UpdateHidden(); }
    }
    private void SetBusy(bool busy) { save.Enabled = !busy && settings.IsInitialized && !settings.IsReadOnly; closeToTray.Enabled = startup.Enabled = !busy && settings.IsInitialized && !settings.IsReadOnly; UpdateHidden(); }
    private void UpdateHidden() { hidden.Enabled = !saving && settings.IsInitialized && closeToTray.Checked && startup.Checked && !settings.IsReadOnly; if (!hidden.Enabled && !saving && settings.IsInitialized) hidden.Checked = false; }
    private void OnSettingsChanged(object? sender, EventArgs e) => Render();
    private void Render()
    {
        if (!saving && settings.IsInitialized) { closeToTray.Checked = settings.Current.CloseToTray; startup.Checked = settings.Current.StartWithWindows; hidden.Checked = settings.Current.StartHidden; }
        closeToTray.Enabled = startup.Enabled = save.Enabled = settings.IsInitialized && !settings.IsReadOnly && !saving;
        UpdateHidden();
        if (settings.Error is not null) { status.Text = settings.Error; status.ForeColor = EspressoTheme.Error; }
        else if (!settings.IsInitialized) { status.Text = settings.IsInitializing ? "Loading settings..." : "Settings could not be loaded."; status.ForeColor = EspressoTheme.Muted; }
        else if (status.Text.Length == 0) { status.Text = settings.StartupStatusText; status.ForeColor = EspressoTheme.Muted; }
    }
    protected override void Dispose(bool disposing) { if (disposing) settings.Changed -= OnSettingsChanged; base.Dispose(disposing); }
}
