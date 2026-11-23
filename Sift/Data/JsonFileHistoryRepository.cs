using System.Text.Json;
using System.Text.Json.Serialization;
using Sift.Models;
using Sift.Services;

namespace Sift.Data;

public sealed class JsonFileHistoryRepository : IFileHistoryRepository
{
    public static string DefaultFilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sift", "history.json");
    private readonly string path;
    private readonly IJsonFileStore files;
    private readonly Func<IDisposable> acquireLock;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        IgnoreReadOnlyProperties = true
    };

    public JsonFileHistoryRepository(string? filePath = null, IJsonFileStore? fileStore = null, Func<IDisposable>? acquireLock = null)
    {
        path = Path.GetFullPath(filePath ?? DefaultFilePath);
        if (fileStore is not null && acquireLock is null)
            throw new ArgumentException("A custom history store must provide its own scoped locking mechanism.");
        files = fileStore ?? new HistoryJsonFileStore();
        this.acquireLock = acquireLock ?? (() => AcquireProductionLock(path));
    }

    public IFileHistorySession Open()
    {
        var lease = acquireLock();
        try
        {
            List<FileHistoryEntry> entries;
            string json;
            try { json = files.ReadAllText(path); }
            catch (FileNotFoundException) { return new Session(this, lease, [], null); }
            // Üst dizin veya erişim hatası "boş geçmiş" sayılmaz.
            entries = JsonSerializer.Deserialize<List<FileHistoryEntry>>(json, Options)
                ?? throw new JsonException("History cannot be a null JSON value.");
            if (entries.Any(e => !IsValid(e)) || entries.Select(e => e.Id).Distinct().Count() != entries.Count)
                throw new JsonException("History contains an invalid or duplicate record. The file is preserved.");
            return new Session(this, lease, entries, json);
        }
        catch { lease.Dispose(); throw; }
    }

    internal static bool IsValid(FileHistoryEntry? e)
    {
        if (e is null || e.Id == Guid.Empty || e.BatchId == Guid.Empty || e.RuleId == Guid.Empty
            || !Enum.IsDefined(e.State) || !Enum.IsDefined(e.Origin) || !ValidSnapshot(e.Before)
            || (e.Origin == MoveOrigin.Automatic && (e.AutomaticSessionId is null || e.AutomaticSessionId == Guid.Empty))
            || (e.Origin == MoveOrigin.Manual && e.AutomaticSessionId is not null)
            || (e.After is not null && !ValidSnapshot(e.After))
            || (e.After is not null && !FileMoveService.SameObjectAndContents(e.Before, e.After))
            || (e.State is FileHistoryState.Moved or FileHistoryState.UndoPending or FileHistoryState.Undone && e.After is null)
            || string.IsNullOrWhiteSpace(e.FileName) || e.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        try
        {
            string source = PreviewPathService.NormalizeFolder(e.OriginalPath);
            string moved = PreviewPathService.NormalizeFolder(e.MovedPath);
            string folder = PreviewPathService.NormalizeFolder(e.SourceFolder);
            return source.Equals(e.OriginalPath, StringComparison.OrdinalIgnoreCase)
                && moved.Equals(e.MovedPath, StringComparison.OrdinalIgnoreCase)
                && !source.Equals(moved, StringComparison.OrdinalIgnoreCase)
                && PreviewPathService.IsInside(source, folder)
                && Path.GetFileName(source).Equals(e.FileName, StringComparison.Ordinal)
                && Path.GetFileName(moved).Equals(e.FileName, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    private static bool ValidSnapshot(FileSnapshot? s) => s?.Identity is { } id && s.Length >= 0
        && s.Sha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit)
        && id.FileId != 0 && id.LinkCount == 1 && id.PhysicalPath is { Length: > 0 };

    private sealed class Session(JsonFileHistoryRepository owner, IDisposable lease, List<FileHistoryEntry> entries, string? expectedJson) : IFileHistorySession
    {
        private bool disposed;
        private bool faulted;
        public IReadOnlyList<FileHistoryEntry> Entries => entries.AsReadOnly();
        public void Save(FileHistoryEntry entry)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (faulted) throw new IOException("This history session cannot be used after a write error. Reload history.");
            if (!IsValid(entry)) throw new JsonException("The invalid history record was not saved.");
            var next = entries.Where(e => e.Id != entry.Id).Append(entry).ToList();
            string temporary = owner.path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool created = false;
            try
            {
                string? current;
                try { current = owner.files.ReadAllText(owner.path); }
                catch (FileNotFoundException) { current = null; }
                if (current != expectedJson) throw new IOException("History was changed or deleted by another process. Existing contents are preserved.");
                string json = JsonSerializer.Serialize(next, Options);
                owner.files.WriteNewText(temporary, json);
                created = true;
                owner.files.ReplaceFile(temporary, owner.path);
                entries = next; // Bellek yalnızca başarılı atomik değiştirmeden sonra güncellenir.
                expectedJson = json;
            }
            catch { faulted = true; throw; }
            finally { if (created) owner.files.DeleteIfExists(temporary); }
        }
        public void Dispose() { if (!disposed) { disposed = true; lease.Dispose(); } }
    }

    private static IDisposable AcquireProductionLock(string file)
    {
        string folder = Path.GetDirectoryName(file)!;
        using (var existing = WindowsFileSafety.LockDirectories(folder, allowMissing: true))
        {
            foreach (string missing in existing.Missing)
            {
                Directory.CreateDirectory(existing.Last.PhysicalPath + "\\" + Path.GetFileName(missing));
                var child = WindowsFileSafety.OpenDirectory(missing);
                if (!WindowsFileSafety.SameParent(child.PhysicalPath, existing.Last.PhysicalPath))
                { child.Dispose(); throw new IOException("The history folder's physical path does not match."); }
                existing.Add(child);
            }
        }
        var chain = WindowsFileSafety.LockDirectories(folder, allowMissing: false, moveTarget: true);
        try
        {
            string lockPath = file + ".lock";
            var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            try
            {
                var identity = WindowsFileSafety.Identity(stream.SafeFileHandle, lockPath);
                if (!WindowsFileSafety.SameParent(identity.PhysicalPath, chain.Last.PhysicalPath))
                    throw new IOException("The history lock's physical path does not match.");
                // Mevcut JSON bağlantı/hard link ise okunmaz; kilit dosyası kesilmez/silinmez.
                if (PreviewPathService.GetAttributesIfPresent(file) is not null)
                { using var handle = WindowsFileSafety.OpenFile(file, forMove: false); WindowsFileSafety.Identity(handle, file); }
                return new Lease(stream, chain);
            }
            catch { stream.Dispose(); throw; }
        }
        catch { chain.Dispose(); throw; }
    }

    private sealed class Lease(IDisposable stream, IDisposable chain) : IDisposable
    {
        public void Dispose() { stream.Dispose(); chain.Dispose(); }
    }

    private sealed class HistoryJsonFileStore : IJsonFileStore
    {
        private readonly JsonFileStore inner = new(flushToDisk: true);
        public string ReadAllText(string path)
        {
            using var handle = WindowsFileSafety.OpenFile(path, forMove: false);
            WindowsFileSafety.Identity(handle, path); // Aynı açık nesne: bağlantı/hard link yok; yazma/silme paylaşılmaz.
            using var stream = new FileStream(handle, FileAccess.Read);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void WriteNewText(string path, string text) => inner.WriteNewText(path, text);
        public void ReplaceFile(string source, string destination) => inner.ReplaceFile(source, destination);
        public void DeleteIfExists(string path) => inner.DeleteIfExists(path);
    }
}
