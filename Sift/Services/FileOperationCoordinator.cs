namespace Sift.Services;

// Aynı süreçteki manuel taşıma, otomatik taşıma ve Undo tek kapıyı paylaşır.
// Süreçler arası geçmiş kilidi ayrıca JsonFileHistoryRepository'de korunur.
public sealed class FileOperationCoordinator
{
    public static FileOperationCoordinator Shared { get; } = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sync = new();
    private Action? stopAutomatic;
    private readonly CancellationTokenSource shutdown = new();
    public bool IsClosing => shutdown.IsCancellationRequested;

    public IDisposable RegisterAutomaticStop(Action stop)
    {
        lock (sync)
        {
            if (IsClosing) throw new InvalidOperationException("Sift is closing. New monitoring sessions cannot start.");
            if (gate.CurrentCount == 0) throw new InvalidOperationException("A file operation is in progress. Monitoring cannot start.");
            if (stopAutomatic is not null) throw new InvalidOperationException("An Auto Organize session is already running.");
            stopAutomatic = stop;
        }
        return new Lease(() => { lock (sync) if (stopAutomatic == stop) stopAutomatic = null; });
    }

    public void StopAutomatic()
    {
        Action? stop;
        lock (sync) stop = stopAutomatic;
        stop?.Invoke();
    }

    internal IDisposable Enter(CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown.Token);
        gate.Wait(linked.Token);
        if (IsClosing) { gate.Release(); throw new OperationCanceledException("Sift is closing."); }
        return new Lease(() => gate.Release());
    }

    public void BeginShutdown() { shutdown.Cancel(); StopAutomatic(); }
    public async Task WaitForIdleAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        gate.Release();
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? pending = release;
        public void Dispose() => Interlocked.Exchange(ref pending, null)?.Invoke();
    }
}
