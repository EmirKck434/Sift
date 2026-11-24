using Sift.Data;
using Sift.Models;

namespace Sift.Services;

public enum RulesLoadState { Idle, Loading, AwaitingUi, Completed, RepositoryFailed, UiUpdateFailed, NotApplied, Cancelled }

// Load and Save share one editing-session gate. Commands/callbacks belong to the UI thread.
// Worker/timeout transitions use the same lock; a UI deadline never cancels repository I/O.
public sealed class RulesLoadOperation(IRuleRepository repository, TimeSpan? dispatchTimeout = null)
{
    private readonly object sync = new();
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private readonly TimeSpan deliveryTimeout = dispatchTimeout is { } timeout
        ? timeout >= TimeSpan.FromMilliseconds(1) && timeout <= TimeSpan.FromMinutes(1)
            ? timeout : throw new ArgumentOutOfRangeException(nameof(dispatchTimeout))
        : TimeSpan.FromSeconds(10);
    private SynchronizationContext? owner;
    private Attempt? active;
    private RulesLoadState state;
    private bool exitPending, shuttingDown, requiresReload;
    private Exception? lastError;

    public RulesLoadState State { get { lock (sync) return state; } }
    public bool IsLoading { get { lock (sync) return active is not null && !active.Completion.Task.IsCompleted; } }
    public bool IsSaveOperation { get { lock (sync) return active?.Saving == true; } }
    public bool SaveWorkerSucceeded { get { lock (sync) return active is { Saving: true, WorkerFinished: true, WorkerStarted: true, ReadError: null }; } }
    public bool IsWorkerRunning { get { lock (sync) return active is { WorkerStarted: true, WorkerFinished: false }; } }
    public bool ExitPending { get { lock (sync) return exitPending; } }
    public bool IsShuttingDown { get { lock (sync) return shuttingDown; } }
    public bool RequiresReload { get { lock (sync) return requiresReload; } }
    public Exception? LastError { get { lock (sync) return lastError; } }
    public bool CanLoad { get { lock (sync) return !IsLoading && !exitPending && !shuttingDown; } }
    public bool AcceptsCommands => CanLoad && !RequiresReload;
    // Notification delivery is a separate phase; it must not rewrite the worker/UI result.
    public void RequireReload() { lock (sync) requiresReload = true; }

    public void SuspendForExit() { lock (sync) exitPending = true; }
    public void ResumeAfterCancelledExit() { lock (sync) if (!shuttingDown) exitPending = false; }
    public Task WaitForIdleAsync() { lock (sync) return active?.Completion.Task ?? Task.CompletedTask; }
    public Task WaitForWorkerAsync() { lock (sync) return active?.WorkerCompletion.Task ?? Task.CompletedTask; }
    public void RequestShutdown()
    {
        lock (sync)
        {
            shuttingDown = true; exitPending = true;
            if (active is { Terminal: false, WorkerStarted: false } notStarted)
            {
                notStarted.WorkerFinished = true; notStarted.WorkerCompletion.TrySetResult();
                Finish(notStarted, RulesLoadState.NotApplied);
            }
            if (active is { Terminal: false, WorkerFinished: true, Presenting: false } attempt)
                Finish(attempt, RulesLoadState.NotApplied);
        }
    }

    public Task StartAsync(Func<bool> confirm, Action started, Action<List<OrganizationRule>> apply,
        Action<Exception> failed, Action finished)
        => StartCore(repository.Load, false, false, confirm, started, apply, failed, finished);

    public Task StartSaveAsync(IReadOnlyCollection<OrganizationRule> rules, Action started,
        Action<List<OrganizationRule>> apply, Action<Exception> failed, Action finished, bool finishAdmittedCommand = false)
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("Rules snapshots must be captured on their owning UI thread.");
        // Clone both the mutable records and their lists before crossing the worker boundary.
        var snapshot = rules.Select(RuleValues.Normalize).ToList();
        return StartCore(() => { repository.Save(snapshot); return snapshot; }, true, finishAdmittedCommand,
            () => true, started, apply, failed, finished);
    }

    private Task StartCore(Func<List<OrganizationRule>> work, bool saving, bool finishAdmittedCommand,
        Func<bool> confirm, Action started, Action<List<OrganizationRule>> apply,
        Action<Exception> failed, Action finished)
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("Rules commands must run on their owning UI thread.");
        Attempt attempt;
        SynchronizationContext context;
        lock (sync)
        {
            if (saving ? IsLoading || shuttingDown || requiresReload || (exitPending && !finishAdmittedCommand) : !CanLoad)
                return WaitForIdleAsync();
            // An explicit recovery Reload may capture a healthy replacement UI context.
            context = (requiresReload ? SynchronizationContext.Current : owner ?? SynchronizationContext.Current)
                ?? throw new InvalidOperationException("Rules loading requires an owning UI synchronization context.");
            if (context.GetType() == typeof(SynchronizationContext))
                throw new InvalidOperationException("Rules loading requires a context that dispatches to its owner thread.");
            owner = context;
            attempt = new Attempt(state, lastError) { Saving = saving };
            active = attempt; state = RulesLoadState.Loading;
        }
        try
        {
            if (!confirm())
            {
                lock (sync)
                {
                    attempt.WorkerFinished = true; attempt.WorkerCompletion.TrySetResult();
                    Finish(attempt, shuttingDown ? RulesLoadState.NotApplied
                        : requiresReload ? attempt.PreviousState : RulesLoadState.Cancelled);
                    lastError = attempt.PreviousError;
                }
                if (!IsShuttingDown) finished();
            }
            else if (IsShuttingDown)
            {
                lock (sync)
                {
                    attempt.WorkerFinished = true; attempt.WorkerCompletion.TrySetResult();
                    Finish(attempt, RulesLoadState.NotApplied);
                }
            }
            else
            {
                started();
                lock (sync)
                {
                    // A started callback can process a nested shutdown/dispose request.
                    if (shuttingDown || attempt.Terminal)
                    {
                        attempt.WorkerFinished = true; attempt.WorkerCompletion.TrySetResult();
                        Finish(attempt, RulesLoadState.NotApplied);
                        return attempt.Completion.Task;
                    }
                    attempt.WorkerStarted = true;
                }
                _ = ReadAsync(attempt, context, work, apply, failed, finished);
            }
        }
        catch (Exception ex) { FailUi(attempt, ex, presentationFailure: true); }
        return attempt.Completion.Task;
    }

    private async Task ReadAsync(Attempt attempt, SynchronizationContext context,
        Func<List<OrganizationRule>> work, Action<List<OrganizationRule>> apply, Action<Exception> failed, Action finished)
    {
        try { attempt.Loaded = await Task.Run(work).ConfigureAwait(false); }
        catch (Exception ex) { attempt.ReadError = ex; }
        lock (sync)
        {
            attempt.WorkerFinished = true; attempt.WorkerCompletion.TrySetResult();
            if (shuttingDown) { Finish(attempt, RulesLoadState.NotApplied); return; }
            state = RulesLoadState.AwaitingUi;
        }
        // Deadline starts after disk I/O, and cannot abandon a callback already executing.
        _ = WatchDeliveryAsync(attempt);
        try { context.Post(_ => Present(attempt, apply, failed, finished), null); }
        catch (Exception ex) { FailUi(attempt, ex); }
    }

    private async Task WatchDeliveryAsync(Attempt attempt)
    {
        bool elapsed = await Task.WhenAny(attempt.Completion.Task, Task.Delay(deliveryTimeout)).ConfigureAwait(false)
            != attempt.Completion.Task;
        if (!elapsed) return;
        lock (sync)
        {
            if (active != attempt || attempt.Terminal || attempt.Presenting) return;
            FailUi(attempt, new TimeoutException("The rules operation result was not acknowledged by the UI in time. Reload is required."));
        }
    }

    private void Present(Attempt attempt, Action<List<OrganizationRule>> apply, Action<Exception> failed, Action finished)
    {
        lock (sync)
        {
            if (active != attempt || attempt.Terminal) return; // Reject late/superseded deliveries.
            if (shuttingDown) { Finish(attempt, RulesLoadState.NotApplied); return; }
            if (Environment.CurrentManagedThreadId != ownerThread)
            { FailUi(attempt, new InvalidOperationException("Rules results were delivered on the wrong thread.")); return; }
            attempt.Presenting = true;
        }
        try
        {
            if (attempt.ReadError is { } error) failed(error);
            else apply((attempt.Loaded ?? throw new InvalidOperationException("The rules repository returned no list."))
                .Select(RuleValues.Normalize).ToList());
            lock (sync)
            {
                // Publishing a validated reload is the only in-session recovery from UI failure.
                if (!attempt.Saving && attempt.ReadError is null && attempt.DispatchError is null && !shuttingDown) requiresReload = false;
                if (attempt.Saving && attempt.ReadError is not null) requiresReload = true;
                if (attempt.DispatchError is not null) requiresReload = true;
                state = shuttingDown ? RulesLoadState.NotApplied
                    : attempt.DispatchError is not null ? RulesLoadState.UiUpdateFailed
                    : attempt.ReadError is null ? RulesLoadState.Completed : RulesLoadState.RepositoryFailed;
                lastError = attempt.DispatchError ?? attempt.ReadError;
                attempt.Terminal = true;
            }
            if (!IsShuttingDown) finished();
            lock (sync) Finish(attempt, state);
        }
        catch (Exception ex) { FailUi(attempt, ex, presentationFailure: true); }
    }

    // Caller holds sync; completion is a drain signal, not a claim of successful loading.
    private void Finish(Attempt attempt, RulesLoadState terminalState)
    {
        if (active == attempt) state = terminalState;
        attempt.Terminal = true;
        attempt.Completion.TrySetResult();
    }

    private void FailUi(Attempt attempt, Exception error, bool presentationFailure = false)
    {
        lock (sync)
        {
            if (active != attempt || (attempt.Terminal && !presentationFailure)) return;
            if (attempt.Presenting && !presentationFailure)
            {
                // Post may queue a callback and then throw while that callback is already running.
                // Keep its drain pending until UI application really finishes.
                attempt.DispatchError = error; lastError = error;
                return;
            }
            if (!attempt.WorkerStarted)
            { attempt.WorkerFinished = true; attempt.WorkerCompletion.TrySetResult(); }
            requiresReload = true; lastError = error;
            Finish(attempt, shuttingDown ? RulesLoadState.NotApplied : RulesLoadState.UiUpdateFailed);
        }
    }

    private sealed class Attempt(RulesLoadState previousState, Exception? previousError)
    {
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WorkerCompletion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public RulesLoadState PreviousState { get; } = previousState;
        public Exception? PreviousError { get; } = previousError;
        public bool Terminal, WorkerStarted, WorkerFinished, Presenting, Saving;
        public List<OrganizationRule>? Loaded;
        public Exception? ReadError;
        public Exception? DispatchError;
    }
}
