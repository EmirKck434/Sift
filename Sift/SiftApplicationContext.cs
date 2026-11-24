using Microsoft.Win32;
using Sift.Data;
using Sift.Forms;
using Sift.Models;
using Sift.Services;

namespace Sift;

public sealed class SiftApplicationContext : ApplicationContext
{
    private readonly MainForm window;
    private readonly Control dispatcher = new();
    private readonly FileOperationCoordinator operations = new();
    private readonly AutomaticOrganizationController automatic;
    private readonly AppSettingsService settings;
    private readonly TrayController tray;
    private readonly Icon icon;
    private readonly Icon windowIcon;
    private Task? exitTask;
    private bool finalClose, disposed, trayCommandBusy;
    private bool startupHidePending;
    private Task? bootstrapTask;
    private System.Windows.Forms.Timer? bootstrapTimer;
    private bool bootstrapApplied;
    private volatile bool systemClosing;
    private AutomaticState lastState;

    // Test/manuel başlatıcılar depoları açıkça enjekte edebilir; varsayılanlar yalnızca gerçek uygulamaya aittir.
    public SiftApplicationContext(bool startupLaunch = false, IRuleRepository? rules = null,
        IFileHistoryRepository? history = null, IAppSettingsRepository? preferences = null,
        WindowsStartupService? startup = null, SingleInstanceService? instance = null)
    {
        UiText.UseEnglishUi();
        rules ??= new JsonRuleRepository(); history ??= new JsonFileHistoryRepository();
        settings = new(preferences ?? new JsonAppSettingsRepository(), startup ?? new WindowsStartupService());
        automatic = new(rules, history, operations);
        window = new MainForm(rules, history, automatic, operations, settings);
        icon = AppIcon.Load(); windowIcon = (Icon)icon.Clone(); window.Icon = windowIcon;
        tray = new TrayController(icon);
        dispatcher.CreateControl(); _ = window.Handle;
        window.CloseRequested += OnCloseRequested;
        window.ExitRequested += (_, _) => RequestExit();
        automatic.ProgressChanged += OnProgress;
        settings.Changed += OnSettingsChanged;
        tray.OpenRequested += ShowWindow;
        tray.ExitRequested += RequestExit;
        tray.ToggleRequested += () => RunUiCommand(ToggleAutomaticAsync);
        tray.RefreshRequested += UpdateTray;
        instance?.Listen(() => Post(ShowWindow));
        SystemEvents.SessionEnding += OnSessionEnding;
        Application.ThreadException += OnThreadException;
        tray.TryShow(); UpdateTray();
        startupHidePending = startupLaunch;
        bootstrapTask = settings.InitializeAsync();
        bootstrapTimer = new System.Windows.Forms.Timer { Interval = 50 };
        bootstrapTimer.Tick += (_, _) => ApplyBootstrapResult();
        bootstrapTimer.Start();
        if (!startupLaunch) ShowWindow(false);
        else window.ShowLifecycleStatus("Loading settings...");
        if (settings.Error is not null) window.ShowLifecycleStatus(settings.Error);
        else if (!tray.IsAvailable) window.ShowLifecycleStatus("The tray icon is unavailable. The window will stay accessible; closing it will exit Sift safely.");
    }
    private void ApplyBootstrapResult()
    {
        if (disposed || window.IsDisposed || bootstrapApplied || bootstrapTask is null || !bootstrapTask.IsCompleted || exitTask is not null) return;
        bootstrapApplied = true;
        bootstrapTimer?.Stop();
        if (settings.Error is not null || !settings.IsInitialized)
        {
            startupHidePending = false;
            ShowWindow(false);
            window.ShowLifecycleStatus(settings.Error ?? "Settings could not be loaded.");
            UpdateTray();
            return;
        }
        if (startupHidePending)
        {
            startupHidePending = false;
            if (settings.Current.StartHidden && settings.Current.CloseToTray && tray.IsAvailable) HideWindow();
            else ShowWindow(false);
        }
        UpdateTray();
    }
    private void Post(Action action)
    {
        if (disposed || dispatcher.IsDisposed || !dispatcher.IsHandleCreated) return;
        try { dispatcher.BeginInvoke((Action)(() => { if (!disposed) action(); })); }
        catch (InvalidOperationException) { }
    }
    private void ShowWindow() => ShowWindow(true);
    private void ShowWindow(bool userInitiated)
    {
        if (disposed || finalClose || window.IsDisposed) return;
        if (userInitiated) startupHidePending = false;
        window.ShowInTaskbar = true;
        window.Show();
        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
        foreach (var owned in window.OwnedForms.Where(f => f.Visible)) owned.Activate();
    }
    private void HideWindow()
    {
        if (!settings.IsInitialized || !tray.IsAvailable || exitTask is not null || window.HasModalInteraction) { ShowWindow(); return; }
        // Hide görev çubuğundan da kaldırır; ShowInTaskbar değiştirilerek handle
        // yeniden oluşturulmaz. Görünümler ve olay bağlantıları aynı kalır.
        window.Hide();
        if (!settings.Current.TrayNoticeShown && tray.Notify("Sift is running in the background", "The window is hidden. Active monitoring continues. Select Exit Sift to quit completely."))
            _ = settings.RememberTrayNoticeAsync();
    }
    private void OnCloseRequested(object? sender, FormClosingEventArgs e)
    {
        if (finalClose) return;
        if (!settings.IsInitialized && e.CloseReason == CloseReason.UserClosing)
        { e.Cancel = true; RequestExit(); return; }
        var intent = AppLifecyclePolicy.Decide(e.CloseReason, settings.Current.CloseToTray, tray.IsAvailable, window.HasModalInteraction, exitTask is not null);
        if (intent == AppCloseIntent.SystemShutdown)
        {
            systemClosing = true; window.RequestShutdown(true); RequestExit();
            return; // İşletim sistemi kapanışını iptal etme ve gizlemeye dönüştürme.
        }
        e.Cancel = true;
        if (exitTask is not null) return;
        if (intent == AppCloseIntent.WaitForDialog) window.ShowLifecycleStatus("Finish the open operation or confirmation dialog before hiding the window.");
        else if (intent == AppCloseIntent.Hide) HideWindow();
        else RequestExit();
    }
    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        // SystemEvents farklı iş parçacığından gelebilir; burada UI'ya dokunulmaz.
        systemClosing = true; automatic.RequestShutdown(); operations.BeginShutdown();
        Post(() => { if (!window.IsDisposed) window.RequestShutdown(true); RequestExit(); });
        // e.Cancel hiçbir zaman true yapılmaz. OS sonlandırırsa journal kurtarma kullanılır.
    }
    private void RequestExit()
    {
        if (exitTask is not null || disposed) return;
        settings.SuspendForExit();
        // Task atanmadan önce çalışan senkron callback'ler de ikinci akış başlatamasın.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        exitTask = completion.Task;
        _ = FinishExitAsync(completion);
    }
    private async Task FinishExitAsync(TaskCompletionSource completion)
    {
        try
        {
            UpdateTray();
            if (!systemClosing)
            {
                ShowWindow();
                bool approved = await window.ConfirmExitAsync(() => systemClosing);
                if (!approved && !systemClosing)
                {
                    exitTask = null;
                    settings.ResumeAfterCancelledExit();
                    completion.TrySetResult();
                    UpdateTray();
                    return;
                }
            }
            if (!systemClosing)
            {
                ShowWindow();
                await window.PrepareForExitAsync();
            }
            else
            {
                automatic.RequestShutdown(); operations.BeginShutdown();
                await automatic.StopAsync("Windows is signing out.");
                await operations.WaitForIdleAsync();
            }
            await window.WaitForRulesIdleAsync();
            await settings.WaitForIdleAsync();
            await automatic.DisposeAsync();
            finalClose = true;
            tray.Dispose();
            if (!window.IsDisposed) window.Close();
            completion.TrySetResult(); ExitThread();
        }
        catch (Exception ex)
        {
            // Hata halinde zorla Exit/kill yok; dosya sonucu kesinleşmeden süreç sonlandırılmaz.
            completion.TrySetException(ex);
            _ = completion.Task.Exception; // Beklenmeyen UI kapanış hatası gözlemlenir; arka planda yutulmaz.
            exitTask = null; // A failed attempt must not permanently block an explicit retry.
            settings.ResumeAfterCancelledExit();
            if (!systemClosing && !window.IsDisposed) { ShowWindow(); window.ShowLifecycleStatus("Unable to exit safely. Sift remains open; operations will not restart. " + ex.Message); }
        }
    }
    private async Task ToggleAutomaticAsync()
    {
        if (exitTask is null && automatic.IsPreparing) { await automatic.StopAsync(); UpdateTray(); return; }
        if (exitTask is not null || trayCommandBusy) return;
        if (window.HasModalInteraction) { ShowWindow(); window.ShowLifecycleStatus("Finish the open operation or confirmation dialog first."); return; }
        trayCommandBusy = true; UpdateTray();
        try
        {
            if (automatic.Progress.State == AutomaticState.Watching) await automatic.PauseAsync();
            else
            {
                ShowWindow(); window.SelectAutomaticScreen();
                await window.ConfirmAutomaticStartAsync(automatic.CanResume);
            }
        }
        finally { trayCommandBusy = false; UpdateTray(); }
    }
    private async void RunUiCommand(Func<Task> command)
    {
        try { await command(); }
        catch (Exception ex)
        {
            ShowWindow(); if (!window.IsDisposed) window.ShowLifecycleStatus("The operation could not be completed. " + ex.Message);
            UpdateTray();
        }
    }
    private void OnProgress(AutomaticProgress progress) => Post(() =>
    {
        UpdateTray();
        if (progress.State == AutomaticState.Faulted && lastState != AutomaticState.Faulted)
            tray.Notify("Sift stopped monitoring", "A security or access error occurred. Open Sift for details. Confirmation is required to restart monitoring.", true);
        lastState = progress.State;
    });
    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (settings.Error is not null)
        { window.ShowLifecycleStatus(settings.Error); tray.Notify("Unable to Save Sift Settings", "The existing file was preserved. Open Settings for details.", true); }
        UpdateTray();
    }
    private void UpdateTray()
    {
        if (disposed || finalClose || !tray.IsAvailable) return;
        tray.Update(automatic.Progress, automatic.CanResume, automatic.SelectedFolder.Length > 0,
            (trayCommandBusy && !automatic.IsPreparing) || window.HasModalInteraction
                || (!automatic.RulesCommandsAvailable && automatic.Progress.State != AutomaticState.Watching), exitTask is not null, automatic.IsPreparing);
    }
    private void OnThreadException(object sender, ThreadExceptionEventArgs e)
    {
        if (disposed || finalClose) return;
        RunUiCommand(async () =>
        {
            await automatic.StopAsync("Monitoring stopped after an interface error. Select Start to begin a new session.");
            ShowWindow(); if (!window.IsDisposed) window.ShowLifecycleStatus("Interface error: " + e.Exception.Message);
        });
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            bootstrapTimer?.Stop(); bootstrapTimer?.Dispose(); bootstrapTimer = null;
            SystemEvents.SessionEnding -= OnSessionEnding; Application.ThreadException -= OnThreadException;
            automatic.ProgressChanged -= OnProgress; settings.Changed -= OnSettingsChanged;
            automatic.RequestShutdown(); tray.Dispose(); window.Dispose(); dispatcher.Dispose(); windowIcon.Dispose(); icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
