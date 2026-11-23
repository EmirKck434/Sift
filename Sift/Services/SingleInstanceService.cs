using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Sift.Services;

public sealed class SingleInstanceService : IDisposable
{
    private readonly Mutex mutex;
    private readonly string activationName;
    private EventWaitHandle? activation;
    private RegisteredWaitHandle? registration;
    private bool owns, disposed;
    public bool IsPrimary => owns;
    // Farklı kurulum yolları aynı ürün/kullanıcı kilidini paylaşır. Testler benzersiz ad verir.
    public SingleInstanceService(string product = "Sift.FileOrganizer")
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new IOException("Unable to read the Windows user identity.");
        string user = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..24];
        string name = product + "." + user;
        activationName = name + ".Activate";
        mutex = new Mutex(true, name + ".Instance", new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false }, out bool created);
        owns = created; // Var olan mutex'i beklemez veya aynı iş parçacığında tekrar sahiplenmez.
        if (owns)
        {
            try { activation = new EventWaitHandle(false, EventResetMode.AutoReset, activationName,
                new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }); }
            catch { mutex.ReleaseMutex(); mutex.Dispose(); owns = false; throw; }
        }
    }
    public void Listen(Action show)
    {
        if (!owns || activation is null) throw new InvalidOperationException("No primary instance is available.");
        registration = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);
    }
    public bool SignalExisting()
    {
        try
        {
            using var existing = EventWaitHandle.OpenExisting(activationName, new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true });
            return existing.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { return false; } // Başka oturum veya henüz hazırlanan ilk örnek.
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; registration?.Unregister(null); activation?.Dispose();
        if (owns) { mutex.ReleaseMutex(); owns = false; } // Program'ın STA iş parçacığında bırakılır.
        mutex.Dispose();
    }
}
