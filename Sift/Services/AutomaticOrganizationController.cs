using System.Text.Json;
using Sift.Data;
using Sift.Models;

namespace Sift.Services;

// Commands/results use the caller's UI context; the watchdog never reads WinForms controls.
public sealed class AutomaticOrganizationController : IAsyncDisposable
{
    private readonly AutomaticOrganizationService service;
    private readonly IRuleRepository preparationRules;
    private readonly object admission = new();
    private readonly System.Threading.Timer timer;
    private Task<Preparation>? worker;
    private Attempt? attempt;
    private string? pausedRules, preparationMessage;
    private bool paused;
    private volatile bool closing, exitPending, rulesNotificationBlocked;
    private long revision;
    private sealed record Preparation(string? Fingerprint, Exception? Error);
    private sealed class Attempt(string folder, string? expected)
    {
        internal readonly string Folder = folder;
        internal readonly string? Expected = expected;
        internal readonly long Started = Environment.TickCount64;
        internal readonly TaskCompletionSource<bool> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<bool>? ServiceStart;
        internal string? Fingerprint;
        internal SynchronizationContext? Context;
        internal bool DeliveryPending;
        internal long DeliveryStarted;
    }
    public string SelectedFolder { get; private set; } = "";
    public bool IsPreparing { get { lock (admission) return attempt is { ServiceStart: null }; } }
    public bool HasPreparationWorker => worker is { IsCompleted: false };
    public AutomaticProgress Progress => View(service.GetProgress(), Interlocked.Read(ref revision));
    private AutomaticProgress View(AutomaticProgress progress, long displayRevision)
    {
        lock (admission) return progress with { Revision = displayRevision,
            State = attempt is { ServiceStart: null } ? AutomaticState.Starting : progress.State,
            Message = preparationMessage ?? progress.Message };
    }
    public bool CanResume => paused && pausedRules is not null && !IsClosing && Progress.State == AutomaticState.Stopped;
    public bool IsClosing => closing || exitPending;
    public Func<bool> CanStartWithRules { get; set; } = () => true;
    public bool RulesCommandsAvailable => !rulesNotificationBlocked && CanStartWithRules();
    public event Action<AutomaticProgress>? ProgressChanged;
    public event Action? FilesMoved;
    public AutomaticOrganizationController(IRuleRepository rules, IFileHistoryRepository history,
        FileOperationCoordinator? coordinator = null, AutomaticOrganizationService? service = null)
    {
        preparationRules = rules is JsonRuleRepository json ? json.CreateEditingSession() : rules;
        this.service = service ?? new(rules, history, coordinator);
        this.service.ProgressChanged += OnProgress;
        this.service.FilesMoved += OnMoved;
        timer = new System.Threading.Timer(PollDelivery, null, Timeout.Infinite, Timeout.Infinite);
    }
    private void Publish()
    {
        long displayRevision = Interlocked.Increment(ref revision);
        ProgressChanged?.Invoke(View(service.GetProgress(), displayRevision));
    }
    private void OnProgress(AutomaticProgress progress)
    {
        long displayRevision = Interlocked.Increment(ref revision);
        ProgressChanged?.Invoke(View(progress, displayRevision));
    }
    private void OnMoved() => FilesMoved?.Invoke();
    public void SetRulesNotificationBlock(bool blocked)
    {
        rulesNotificationBlocked = blocked;
        if (blocked) RulesChanged();
    }
    public void RefreshCommandAvailability()
    {
        // Save publishes admission before starting its worker, even if later delivery fails.
        if (!RulesCommandsAvailable)
        {
            paused = false;
            pausedRules = null;
            InvalidatePreparation("Rules are changing. Select Start and confirm again.");
        }
        Publish();
    }
    public void SetFolder(string folder)
    {
        if (IsClosing || attempt is not null || Progress.State is AutomaticState.Starting or AutomaticState.Watching or AutomaticState.Stopping)
            throw new InvalidOperationException("Stop monitoring before changing the folder.");
        SelectedFolder = PreviewPathService.NormalizeFolder(folder); paused = false; pausedRules = null;
        preparationMessage = null; Publish();
    }
    public Task<bool> StartAsync(bool confirmed, bool resume = false)
    {
        if (!confirmed || IsClosing) return Task.FromResult(false);
        if (!RulesCommandsAvailable)
            return Task.FromException<bool>(new InvalidOperationException("Rules are being saved or need reconciliation. Wait for the save to finish, or Reload in Rules before starting monitoring."));
        lock (admission)
        {
            if (IsClosing) return Task.FromResult(false);
            if (attempt is not null || HasPreparationWorker)
                return Task.FromException<bool>(new InvalidOperationException("A previous automatic organization preparation is still running. Please try again later."));
            if (Progress.State is AutomaticState.Starting or AutomaticState.Watching or AutomaticState.Stopping)
                return Task.FromException<bool>(new InvalidOperationException("Stop the current monitoring session first."));
            if (resume && (pausedRules is null || !CanResume))
                return Task.FromException<bool>(new InvalidOperationException("The rules or session have changed. Select Start in Auto Organize and confirm again."));
            string? resumeFingerprint = resume ? pausedRules : null;
            var current = new Attempt(SelectedFolder, resumeFingerprint) { Context = SynchronizationContext.Current };
            attempt = current; paused = false;
            // A failed or cancelled attempt must never leave an old session approval usable.
            pausedRules = null;
            preparationMessage = "Preparing automatic organization…";
            try
            {
                // Task completion is the capacity lease. Stop/timeout cannot release it early.
                var repository = preparationRules;
                worker = Task.Run(() => ReadPreparation(repository));
                timer.Change(50, 50); Publish();
            }
            catch (Exception ex) { FailPreparation(current, ex); }
            return current.Completion.Task;
        }
    }
    private static Preparation ReadPreparation(IRuleRepository repository)
    {
        try
        {
            // Normalize clones mutable lists. One read supplies both snapshot and fingerprint.
            var snapshot = repository.Load().Select(RuleValues.Normalize).ToArray();
            return new(JsonSerializer.Serialize(snapshot), null);
        }
        catch (Exception ex) { return new(null, ex); } // Observed even after Stop or disposal.
    }
    private void PollDelivery(object? state)
    {
        lock (admission)
        {
            var current = attempt;
            if (current is null) return;
            try
            {
                if (IsClosing) { InvalidatePreparation("Preparation cancelled for Exit."); return; }
                if (current.ServiceStart is null && Environment.TickCount64 - current.Started >= 30_000)
                    throw new InvalidOperationException("Rules preparation took too long. The read may still be running. Please try again later.");
                if (current.DeliveryPending)
                {
                    if (Environment.TickCount64 - current.DeliveryStarted >= 10_000)
                        throw new InvalidOperationException("The interface did not accept the preparation result. Select Start to try again.");
                    return;
                }
                if (current.ServiceStart is null ? worker is not { IsCompleted: true } : !current.ServiceStart.IsCompleted) return;
                current.DeliveryPending = true; current.DeliveryStarted = Environment.TickCount64;
                if (current.Context is null) ApplyPreparation(current); // Headless callers own no UI controls.
                else current.Context.Post(_ => ApplyPreparation(current), null);
            }
            catch (Exception ex) { FailPreparation(current, ex); }
        }
    }
    private void ApplyPreparation(Attempt delivered)
    {
        lock (admission)
        {
            var current = attempt;
            if (!ReferenceEquals(current, delivered) || current is null) return;
            current.DeliveryPending = false;
            try
            {
                if (IsClosing || !RulesCommandsAvailable)
                { InvalidatePreparation("Preparation cancelled. Select Start to try again."); return; }
                if (current.ServiceStart is null)
                {
                    // This deadline rejects an attempt, not the still-running disk I/O.
                    if (Environment.TickCount64 - current.Started >= 30_000)
                        throw new InvalidOperationException("Rules preparation took too long. The read may still be running. Please try again later.");
                    if (worker is not { IsCompleted: true }) return;
                    var result = worker.GetAwaiter().GetResult(); // Completed: never waits on disk I/O.
                    if (result.Error is not null) throw new InvalidOperationException("Unable to read rules. " + result.Error.Message, result.Error);
                    if (current.Expected is not null && result.Fingerprint != current.Expected)
                        throw new InvalidOperationException("The rules or session have changed. Select Start in Auto Organize and confirm again.");
                    current.Fingerprint = result.Fingerprint;
                    current.ServiceStart = service.StartAsync(current.Folder, true, result.Fingerprint);
                    preparationMessage = null; Publish();
                }
                if (!ReferenceEquals(attempt, current) || IsClosing) return;
                if (!current.ServiceStart.IsCompleted) return;
                bool started = current.ServiceStart.GetAwaiter().GetResult();
                if (started) pausedRules = current.Fingerprint;
                Publish();
                if (!ReferenceEquals(attempt, current) || IsClosing) return;
                attempt = null; timer.Change(Timeout.Infinite, Timeout.Infinite);
                current.Completion.TrySetResult(started);
            }
            catch (Exception ex) { FailPreparation(current, ex); }
        }
    }
    private void FailPreparation(Attempt current, Exception error)
    {
        if (!ReferenceEquals(attempt, current)) return;
        attempt = null; paused = false; timer.Change(Timeout.Infinite, Timeout.Infinite);
        preparationMessage = (current.ServiceStart is null ? "Automatic organization was not started. "
            : "Automatic organization could not finish starting safely; monitoring is stopping. ") + error.Message;
        if (current.ServiceStart is not null)
        {
            try { service.RequestStop(preparationMessage); }
            catch (Exception stopError) { preparationMessage += " Stop notification failed: " + stopError.Message; }
        }
        current.Completion.TrySetException(new InvalidOperationException(preparationMessage, error));
    }
    private void InvalidatePreparation(string reason)
    {
        lock (admission)
        {
            var current = attempt; attempt = null;
            if (current is null) return;
            timer.Change(Timeout.Infinite, Timeout.Infinite);
            preparationMessage = reason;
            current.Completion.TrySetResult(false);
            if (current.ServiceStart is not null)
            {
                // RequestStop cancels before publishing; a failed observer must not block Exit consent.
                try { service.RequestStop(reason); }
                catch (Exception ex) { preparationMessage += " Stop notification failed: " + ex.Message; }
            }
        }
    }
    public void SuspendForExit()
    { exitPending = true; InvalidatePreparation("Preparation cancelled for Exit. Select Start to begin again."); }
    public void ResumeAfterCancelledExit() { if (!closing) { exitPending = false; Publish(); } }
    public async Task PauseAsync()
    {
        bool wasWatching;
        lock (admission)
        {
            var progress = service.GetProgress();
            wasWatching = progress.State == AutomaticState.Watching;
            // The service may already be Watching while its final UI delivery is queued.
            // Capture the session approval before invalidating that delivery.
            if (wasWatching && attempt?.Fingerprint is { Length: > 0 } approved)
                pausedRules = approved;
        }
        paused = false; InvalidatePreparation("Automatic organization preparation stopped.");
        await service.StopAsync("Paused from the tray. Resume creates a new initial inventory.");
        paused = wasWatching && pausedRules is not null && !IsClosing && Progress.State == AutomaticState.Stopped;
        preparationMessage = null; Publish();
    }
    public Task StopAsync(string reason = "Monitoring stopped. Select Start to begin a new session.")
    {
        paused = false; pausedRules = null; InvalidatePreparation(reason);
        var stopping = service.StopAsync(reason); Publish(); return stopping;
    }
    public void RulesChanged()
    { paused = false; pausedRules = null; InvalidatePreparation("Rules have changed. Select Start and confirm again."); service.RequestStop("Rules have changed. Select Start and confirm again."); }
    public void RequestShutdown()
    { closing = true; paused = false; pausedRules = null; InvalidatePreparation("Exiting Sift; preparation cancelled."); service.RequestStop("Exiting Sift; pending tasks have been cancelled."); }
    public async ValueTask DisposeAsync()
    {
        RequestShutdown(); timer.Dispose();
        await service.DisposeAsync();
        service.ProgressChanged -= OnProgress; service.FilesMoved -= OnMoved;
    }
}
