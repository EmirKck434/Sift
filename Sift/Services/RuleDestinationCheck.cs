using System.Diagnostics;

namespace Sift.Services;

// One read-only check. No UI context, callbacks, repository access or filesystem writes.
public sealed class RuleDestinationCheck
{
    public const int Capacity = 2;
    public const string CapacityMessage = "Previous destination checks are still running. Please try again later.";
    private static readonly SemaphoreSlim slots = new(Capacity, Capacity);
    private readonly object sync = new();
    private RuleDestinationResult? result;
    public Task WorkerCompletion { get; }

    public RuleDestinationCheck(string normalizedPath, Action<string>? validate = null)
        : this(normalizedPath, validate, Acquire()) { }

    private RuleDestinationCheck(string path, Action<string>? validate, Slot slot)
    {
        try { WorkerCompletion = ReadAsync(path, validate ?? PreviewPathService.CheckFolderAncestors, slot); }
        catch { slot.Dispose(); throw; }
    }

    public static bool TryStart(string path, out RuleDestinationCheck? check, Action<string>? validate = null)
    {
        check = null;
        if (!slots.Wait(0)) return false; // No Task, waiter or queue is created on rejection.
        var slot = new Slot();
        try { check = new(path, validate, slot); return true; }
        catch { slot.Dispose(); throw; }
    }

    private static Slot Acquire()
    {
        if (!slots.Wait(0)) throw new InvalidOperationException(CapacityMessage);
        return new Slot();
    }

    public bool TryGetResult(out RuleDestinationResult? completed)
    {
        lock (sync) { completed = result; return completed is not null; }
    }

    private async Task ReadAsync(string path, Action<string> validate, Slot slot)
    {
        Exception? error = null;
        try
        {
            try { await Task.Run(() => validate(path)).ConfigureAwait(false); }
            catch (Exception ex) { error = ex; }
            lock (sync) result = new(error, Stopwatch.GetTimestamp());
        }
        finally { slot.Dispose(); } // Only actual worker completion (including launch failure) releases capacity.
    }

    private sealed class Slot : IDisposable
    {
        private int released;
        public void Dispose() { if (Interlocked.Exchange(ref released, 1) == 0) slots.Release(); }
    }
}

public sealed record RuleDestinationResult(Exception? Error, long CompletedTimestamp);
