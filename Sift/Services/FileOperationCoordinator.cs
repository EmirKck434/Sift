namespace Sift.Services;

// Aynı süreçteki manuel taşıma, otomatik taşıma ve Undo tek kapıyı paylaşır.
// Süreçler arası geçmiş kilidi ayrıca JsonFileHistoryRepository'de korunur.
public sealed class FileOperationCoordinator
{
    public static FileOperationCoordinator Shared { get; } = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sync = new();
    private Action? stopAutomatic;

    public IDisposable RegisterAutomaticStop(Action stop)
    {
        lock (sync)
        {
            if (gate.CurrentCount == 0) throw new InvalidOperationException("Bir dosya işlemi sürüyor; izleme başlatılamaz.");
            if (stopAutomatic is not null) throw new InvalidOperationException("Zaten açık bir otomatik izleme oturumu var.");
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
        gate.Wait(token);
        return new Lease(() => gate.Release());
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? pending = release;
        public void Dispose() => Interlocked.Exchange(ref pending, null)?.Invoke();
    }
}
