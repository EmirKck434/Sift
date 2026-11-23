using Sift.Data;
using Sift.Models;

namespace Sift.Services;

public sealed class AppSettingsService
{
    private readonly IAppSettingsRepository repository;
    private readonly WindowsStartupService startup;
    public AppSettings Current { get; private set; } = new();
    public string? Error { get; private set; }
    public bool IsReadOnly { get; private set; }
    public event EventHandler? Changed;
    public AppSettingsService(IAppSettingsRepository repository, WindowsStartupService startup)
    {
        this.repository = repository; this.startup = startup;
        try { Current = repository.Load(); }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        { IsReadOnly = true; Error = "Unable to read settings. The file is preserved. Background operation and Windows startup are off. " + ex.Message; }
    }
    private bool Owned(string command) => WindowsStartupService.IsSiftCommand(command)
        && (command == Current.OwnedStartupCommand || command == Current.PendingStartupCommand);
    public string StartupStatus()
    {
        try
        {
            string? command = startup.Read();
            if (command is null) return Current.StartWithWindows ? "The startup entry is missing. Save to enable it again." : "Windows startup is off.";
            if (!Owned(command)) return "An entry with this name exists, but its ownership cannot be verified. It will not be changed.";
            return command == startup.Command() ? "Windows startup is enabled for this user." : "The startup path is outdated or different. It will not be repaired automatically. Save your preferences again.";
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex)) { return "Unable to verify startup status: " + ex.Message; }
    }
    public void SavePreferences(bool closeToTray, bool startWithWindows, bool startHidden)
    {
        if (IsReadOnly) throw new IOException(Error);
        string? existing = startup.Read();
        if (existing is not null && !Owned(existing)) throw new IOException("The startup entry could not be verified as belonging to Sift. It was not overwritten or deleted.");
        string? desired = startWithWindows ? startup.Command() : null;
        var requested = Current with { CloseToTray = closeToTray, StartWithWindows = startWithWindows, StartHidden = startHidden && closeToTray && startWithWindows };
        try
        {
            // Niyet diskte olmadan registry'ye dokunma. Kesintide eski/yeni komutun
            // sahiplik makbuzu kalır; kayıt okuma kendiliğinden tamir yapmaz.
            var intent = requested with { PendingStartupCommand = desired };
            repository.Save(intent); Current = intent;
            if (existing != desired) startup.Replace(existing, desired);
            var completed = requested with { OwnedStartupCommand = desired, PendingStartupCommand = null };
            repository.Save(completed); Current = completed; Error = null;
        }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        {
            // Belirsiz kısmi başarısızlıkta registry'yi körlemesine geri yazma.
            // Diskteki niyet korunur; kullanıcıya gerçek durum ayrıca gösterilir.
            IsReadOnly = true; Error = "Settings or startup registration could not be completed. Existing records are preserved. Reopen Sift and check their status. " + ex.Message;
            throw new IOException(Error, ex);
        }
        finally { Changed?.Invoke(this, EventArgs.Empty); }
    }
    public void RememberTrayNotice()
    {
        if (IsReadOnly || Current.TrayNoticeShown) return;
        try { var next = Current with { TrayNoticeShown = true }; repository.Save(next); Current = next; }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex)) { IsReadOnly = true; Error = "Unable to save the notification preference. The file is preserved. " + ex.Message; }
        finally { Changed?.Invoke(this, EventArgs.Empty); }
    }
}
