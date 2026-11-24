using System.Text.Json;
using Sift.Data;
using Sift.Models;

namespace Sift.Services;

// Pencere ve tray aynı oturumu kullanır. Ekran dispose edilmesi servisi kapatmaz.
public sealed class AutomaticOrganizationController : IAsyncDisposable
{
    private readonly AutomaticOrganizationService service;
    private readonly IRuleRepository rules;
    private string? pausedRules;
    private bool paused, commandBusy;
    private volatile bool closing;
    private volatile bool rulesNotificationBlocked;
    public string SelectedFolder { get; private set; } = "";
    public AutomaticProgress Progress => service.GetProgress();
    public bool CanResume => paused && !closing && Progress.State == AutomaticState.Stopped;
    public bool IsClosing => closing;
    // UI admission only: existing sessions keep their own immutable rules and fingerprint checks.
    public Func<bool> CanStartWithRules { get; set; } = () => true;
    public bool RulesCommandsAvailable => !rulesNotificationBlocked && CanStartWithRules();
    public void SetRulesNotificationBlock(bool blocked)
    {
        // Set before RequestStop: observer exceptions cannot reopen Start/Resume admission.
        rulesNotificationBlocked = blocked;
        if (blocked) { paused = false; service.RequestStop("Rule notification failed. Reload Rules before starting again."); }
    }
    public void RefreshCommandAvailability() => ProgressChanged?.Invoke(Progress);
    public event Action<AutomaticProgress>? ProgressChanged;
    public event Action? FilesMoved;
    public AutomaticOrganizationController(IRuleRepository rules, IFileHistoryRepository history,
        FileOperationCoordinator? coordinator = null, AutomaticOrganizationService? service = null)
    {
        this.rules = rules;
        this.service = service ?? new(rules, history, coordinator);
        this.service.ProgressChanged += OnProgress;
        this.service.FilesMoved += OnMoved;
    }
    private void OnProgress(AutomaticProgress progress) => ProgressChanged?.Invoke(progress);
    private void OnMoved() => FilesMoved?.Invoke();
    private string Fingerprint() => JsonSerializer.Serialize(rules.Load().Select(RuleValues.Normalize).ToArray());
    public void SetFolder(string folder)
    {
        if (closing || commandBusy || Progress.State is AutomaticState.Starting or AutomaticState.Watching or AutomaticState.Stopping)
            throw new InvalidOperationException("Stop monitoring before changing the folder.");
        SelectedFolder = PreviewPathService.NormalizeFolder(folder); paused = false; pausedRules = null;
        ProgressChanged?.Invoke(Progress);
    }
    public async Task<bool> StartAsync(bool confirmed, bool resume = false)
    {
        if (!confirmed || closing) return false;
        if (!RulesCommandsAvailable)
            throw new InvalidOperationException("Rules are being saved or need reconciliation. Wait for the save to finish, or Reload in Rules before starting monitoring.");
        if (commandBusy) throw new InvalidOperationException("A monitoring command is already in progress.");
        commandBusy = true;
        try
        {
            if (resume && (!CanResume || pausedRules != Fingerprint()))
            { paused = false; throw new InvalidOperationException("The rules or session have changed. Select Start in Auto Organize and confirm again."); }
            paused = false;
            string fingerprint = Fingerprint();
            bool started = await service.StartAsync(SelectedFolder, true);
            if (started) pausedRules = fingerprint;
            return started;
        }
        finally { commandBusy = false; }
    }
    public async Task PauseAsync()
    {
        bool wasWatching = Progress.State == AutomaticState.Watching;
        paused = false;
        await service.StopAsync("Paused from the tray. Resume creates a new initial inventory.");
        paused = wasWatching && !closing && Progress.State == AutomaticState.Stopped;
        ProgressChanged?.Invoke(Progress);
    }
    public Task StopAsync(string reason = "Monitoring stopped. Select Start to begin a new session.")
    { paused = false; return service.StopAsync(reason); }
    public void RulesChanged()
    { paused = false; service.RequestStop("Rules have changed. Select Start and confirm again."); }
    public void RequestShutdown()
    { closing = true; paused = false; service.RequestStop("Exiting Sift; pending tasks have been cancelled."); }
    public async ValueTask DisposeAsync()
    {
        RequestShutdown();
        await service.DisposeAsync();
        service.ProgressChanged -= OnProgress; service.FilesMoved -= OnMoved;
    }
}
