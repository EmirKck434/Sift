using Sift.Models;

namespace Sift.Services;

public interface IFolderWatchSource : IDisposable
{
    WatchDirectoryIdentity ReadIdentity();
    IReadOnlyList<FileObservation> ReadFiles(int maximumFiles, CancellationToken token, bool requireComplete = true);
    bool HasPendingError { get; }
    WatchSignals TakeSignals();
    void Start();
}

public sealed class FolderWatchService : IFolderWatchSource
{
    private readonly string folder;
    private readonly FileSystemWatcher watcher;
    private int changed;
    private int overflow;
    private Exception? fatalError;

    public FolderWatchService(string folder)
    {
        this.folder = PreviewPathService.NormalizeFolder(folder);
        FileMoveService.RejectProtectedPath(this.folder);
        WindowsFileSafety.RequirePath(this.folder);
        if (this.folder.Equals(Path.GetPathRoot(this.folder), StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("A drive root cannot be monitored. Choose a specific folder.");
        watcher = new FileSystemWatcher(this.folder)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.CreationTime
        };
        watcher.Created += OnChanged;
        watcher.Changed += OnChanged;
        watcher.Renamed += (_, _) => Interlocked.Exchange(ref changed, 1);
        watcher.Deleted += OnChanged;
        watcher.Error += (_, e) =>
        {
            if (e.GetException() is InternalBufferOverflowException) Interlocked.Exchange(ref overflow, 1);
            else Interlocked.Exchange(ref fatalError, e.GetException());
        };
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => Interlocked.Exchange(ref changed, 1);
    public void Start() => watcher.EnableRaisingEvents = true;
    public bool HasPendingError => Volatile.Read(ref overflow) != 0 || Volatile.Read(ref fatalError) is not null;
    public WatchSignals TakeSignals() => new(Interlocked.Exchange(ref changed, 0) != 0,
        Interlocked.Exchange(ref overflow, 0) != 0, Interlocked.Exchange(ref fatalError, null));

    public WatchDirectoryIdentity ReadIdentity()
    {
        using var chain = WindowsFileSafety.LockDirectories(folder, allowMissing: false, moveTarget: true);
        var info = WindowsFileSafety.Information(chain.Last.Handle);
        ulong id = ((ulong)info.IndexHigh << 32) | info.IndexLow;
        if (id == 0) throw new IOException("The monitored folder's identity could not be verified.");
        return new(chain.Last.PhysicalPath, info.VolumeSerial, id);
    }

    public IReadOnlyList<FileObservation> ReadFiles(int maximumFiles, CancellationToken token, bool requireComplete = true)
    {
        // Metadata taraması üreticilerin başka dosya oluşturmasını/rename etmesini
        // engellemez. DELETE paylaşılmaz; fiziksel kök tarama sonunda tekrar doğrulanır.
        using var chain = WindowsFileSafety.LockDirectories(folder, allowMissing: false, moveTarget: true);
        var result = new List<FileObservation>();
        int entries = 0;
        // Başlangıçta okunamayan girdi tam envanteri reddeder. Canlı taramada
        // böyle girdiler kimliği doğrulanmamış bekleme adayları olarak döner.
        foreach (string path in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            if (++entries > maximumFiles) throw new IOException("The monitoring file or entry limit was exceeded. Auto Organize stopped.");
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0) continue;
                using var handle = WindowsFileSafety.OpenForObservation(path);
                WindowsFileSafety.ValidateCanonicalName(handle, path);
                var info = WindowsFileSafety.Information(handle);
                string physical = WindowsFileSafety.FinalPath(handle, 1);
                if (!WindowsFileSafety.SameParent(physical, chain.Last.PhysicalPath)) throw new IOException("The file's physical parent path does not match the monitored folder.");
                ulong id = ((ulong)info.IndexHigh << 32) | info.IndexLow;
                if (id == 0) throw new IOException("Unable to read a file identity for the inventory.");
                result.Add(new(path, new(physical, info.VolumeSerial, id, info.LinkCount), info.Length,
                    info.Modified.Utc, info.Created.Utc, info.Attributes));
            }
            catch (Exception ex) when (!requireComplete && FileMoveService.IsHistoryError(ex))
            {
                // Canlı izleme sırasında erişilemeyen dosya yalnızca bekleme adayıdır.
                // Başlangıç envanterinde bu tolerans kullanılmaz.
                result.Add(new(path, new("", 0, 0, 0), 0, default, default, 0, ex.Message));
            }
        }
        chain.Validate();
        return result;
    }

    public void Dispose() => watcher.Dispose();
}
