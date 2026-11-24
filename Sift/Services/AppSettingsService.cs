using Sift.Data;
using Sift.Models;

namespace Sift.Services;

public enum SettingsWriteStatus { Saved, Failed, Rejected, Uncertain }
public sealed record SettingsWriteResult(SettingsWriteStatus Status, string? Message = null)
{ public bool Succeeded => Status == SettingsWriteStatus.Saved; }

public sealed class AppSettingsService
{
    private readonly IAppSettingsRepository repository;
    private readonly WindowsStartupService startup;
    private readonly object sync = new();
    private SynchronizationContext? ownerContext;
    private Task? activeWrite;
    private bool exitPending;
    public AppSettings Current { get; private set; } = new();
    public string? Error { get; private set; }
    public bool IsReadOnly { get; private set; }
    public bool IsWriting { get { lock (sync) return activeWrite is { IsCompleted: false }; } }
    public event EventHandler? Changed;
    public AppSettingsService(IAppSettingsRepository repository, WindowsStartupService startup)
    {
        this.repository = repository; this.startup = startup;
        try { Current = repository.Load(); }
        catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
        { IsReadOnly = true; Error = "Unable to read settings. The file is preserved. Background operation and Windows startup are off. " + ex.Message; }
    }
    public void AttachOwnerContext(SynchronizationContext? context)
    { if (context is not null && context.GetType() != typeof(SynchronizationContext)) lock (sync) ownerContext ??= context; }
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
    public Task<SettingsWriteResult> SavePreferencesAsync(bool closeToTray, bool startWithWindows, bool startHidden)
    {
        lock (sync)
        {
            if (IsReadOnly) return Task.FromResult(new SettingsWriteResult(SettingsWriteStatus.Rejected, Error));
            if (exitPending || IsWriting) return Task.FromResult(new SettingsWriteResult(SettingsWriteStatus.Rejected, "Another settings update is already in progress or Sift is closing."));
            var requested = Current with { CloseToTray = closeToTray, StartWithWindows = startWithWindows, StartHidden = startHidden && closeToTray && startWithWindows };
            return StartWriteLocked(() => PersistPreferences(requested));
        }
    }
    public void SavePreferences(bool closeToTray, bool startWithWindows, bool startHidden)
    {
        var result = SavePreferencesAsync(closeToTray, startWithWindows, startHidden).GetAwaiter().GetResult();
        if (!result.Succeeded) throw new IOException(result.Message ?? "Settings could not be saved.");
    }
    public Task<SettingsWriteResult> RememberTrayNoticeAsync()
    {
        lock (sync)
        {
            if (IsReadOnly || Current.TrayNoticeShown) return Task.FromResult(new SettingsWriteResult(SettingsWriteStatus.Rejected, Error));
            if (exitPending || IsWriting) return Task.FromResult(new SettingsWriteResult(SettingsWriteStatus.Rejected, "Another settings update is already in progress or Sift is closing."));
            var next = Current with { TrayNoticeShown = true };
            return StartWriteLocked(() => PersistSimple(next));
        }
    }
    public void RememberTrayNotice() => RememberTrayNoticeAsync().GetAwaiter().GetResult();
    public void SuspendForExit() { lock (sync) exitPending = true; }
    public void ResumeAfterCancelledExit() { lock (sync) exitPending = false; }
    public Task WaitForIdleAsync() { lock (sync) return activeWrite ?? Task.CompletedTask; }
    private Task<SettingsWriteResult> StartWriteLocked(Func<SettingsWriteResult> work)
    {
        var completion = new TaskCompletionSource<SettingsWriteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        activeWrite = completion.Task;
        try
        {
            _ = Task.Run(() =>
            {
                SettingsWriteResult result;
                try { result = work(); }
                catch (Exception ex) when (FileMoveService.IsHistoryError(ex))
                { lock (sync) { IsReadOnly = true; Error = "Settings or startup registration could not be completed. Existing records are preserved. Reopen Sift and check their status. " + ex.Message; } result = new SettingsWriteResult(SettingsWriteStatus.Uncertain, Error); }
                catch (Exception ex)
                { lock (sync) Error = "Settings could not be saved. Your existing records were preserved. " + ex.Message; result = new SettingsWriteResult(SettingsWriteStatus.Failed, Error); }
                lock (sync) activeWrite = null;
                completion.TrySetResult(result); PublishChanged();
            });
        }
        catch (Exception ex) { activeWrite = null; completion.TrySetResult(new SettingsWriteResult(SettingsWriteStatus.Failed, ex.Message)); }
        return completion.Task;
    }
    private SettingsWriteResult PersistSimple(AppSettings next)
    { repository.Save(next); lock (sync) { Current = next; Error = null; } return new SettingsWriteResult(SettingsWriteStatus.Saved); }
    private SettingsWriteResult PersistPreferences(AppSettings requested)
    {
        string? existing = startup.Read();
        if (existing is not null && !Owned(existing)) throw new IOException("The startup entry could not be verified as belonging to Sift. It was not overwritten or deleted.");
        string? desired = requested.StartWithWindows ? startup.Command() : null;
        var intent = requested with { PendingStartupCommand = desired };
        repository.Save(intent); lock (sync) Current = intent;
        if (existing != desired) startup.Replace(existing, desired);
        var completed = requested with { OwnedStartupCommand = desired, PendingStartupCommand = null };
        repository.Save(completed); lock (sync) { Current = completed; Error = null; }
        return new SettingsWriteResult(SettingsWriteStatus.Saved);
    }
    private void PublishChanged()
    {
        void InvokeSubscribers()
        {
            foreach (var subscriber in Changed?.GetInvocationList() ?? [])
            {
                try { ((EventHandler)subscriber)(this, EventArgs.Empty); }
                catch (Exception ex)
                {
                    lock (sync) Error ??= "Settings were saved, but a user-interface notification failed. Reopen the affected screen. " + ex.Message;
                }
            }
        }
        SynchronizationContext? context; lock (sync) context = ownerContext;
        if (context is null) { InvokeSubscribers(); return; }
        try { context.Post(_ => InvokeSubscribers(), null); } catch { }
    }
}
