using System.Text;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// Mantıksal yol + oluşturma kaydı koruması; OS sandbox'ı veya dosya kimliği kanıtı değildir.
internal sealed class TestWorkspace
{
    private readonly HashSet<string> ownedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> ownedDirectories = new(StringComparer.OrdinalIgnoreCase);
    public string Root { get; }

    private TestWorkspace(string root)
    {
        Root = root;
        ownedDirectories.Add(root);
    }

    public static TestWorkspace Create()
    {
        string temporaryFolder = Path.GetFullPath(Path.GetTempPath());
        if (!Path.IsPathFullyQualified(temporaryFolder) || temporaryFolder.StartsWith(@"\\"))
            throw new IOException("Testler yalnızca yerel bir geçici klasörde çalışabilir.");
        if (temporaryFolder.Contains('~'))
        {
            // TEMP ortamı 8.3 kullanıcı adı içerebilir. OS dizin sorgusundan uzun
            // adları al; üretimin kısa ad reddini test için kapatma.
            string current = Path.GetPathRoot(temporaryFolder)!;
            foreach (string segment in temporaryFolder[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                RejectLinks(current);
                var matches = Directory.EnumerateDirectories(current, segment, SearchOption.TopDirectoryOnly).ToArray();
                if (matches.Length != 1) throw new IOException("TEMP klasörünün uzun adı güvenilir biçimde çözülemedi.");
                current = Path.GetFullPath(matches[0]);
            }
            temporaryFolder = current;
            if (temporaryFolder.Contains('~')) throw new IOException("Uzun TEMP yolu doğrulanamadı; test başlatılmadı.");
        }
        RejectLinks(temporaryFolder);
        string root = Path.Combine(temporaryFolder, "Sift.Tests", Guid.NewGuid().ToString("N"));
        RejectLinks(root);
        if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Test kökü zaten var.");
        Directory.CreateDirectory(root);
        RejectLinks(root);
        return new TestWorkspace(root);
    }

    public string EnsureOwnedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\"))
            throw new InvalidOperationException("Test yolu yerel ve tam bir yol olmalıdır.");
        string fullPath = Path.GetFullPath(path);
        if (!string.Equals(fullPath, Root, StringComparison.OrdinalIgnoreCase)
            && !fullPath.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Testin geçici kökü dışındaki dosyalara erişimi engellendi.");
        string relative = Path.GetRelativePath(Root, fullPath);
        if (relative.Contains(':')) throw new InvalidOperationException("Alternatif veri akışı test yolu olarak kullanılamaz.");
        if (relative != ".")
        {
            foreach (string segment in relative.Split(Path.DirectorySeparatorChar))
            {
                string stem = segment.Split('.')[0].ToUpperInvariant();
                bool deviceName = stem is "CON" or "PRN" or "AUX" or "NUL"
                    || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "123456789¹²³".Contains(stem[3]));
                if (segment.EndsWith('.') || segment.EndsWith(' ') || deviceName
                    || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidOperationException("Test yolu belirsiz veya ayrılmış bir Windows adı içeriyor.");
            }
        }
        RejectLinks(fullPath);
        for (string? current = Path.GetDirectoryName(fullPath);
            current is not null && current.StartsWith(Root, StringComparison.OrdinalIgnoreCase);
            current = Path.GetDirectoryName(current))
        {
            if (GetAttributes(current) is not null && !ownedDirectories.Contains(current))
                throw new InvalidOperationException("Testin oluşturmadığı bir üst klasör kullanılamaz.");
        }
        return fullPath;
    }

    private static FileAttributes? GetAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static void RejectLinks(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if (GetAttributes(current) is { } attributes && (attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Test yollarında junction/symlink/reparse point kullanılamaz.");
        }
    }

    private string CheckFile(string path, bool mustExist = false)
    {
        string fullPath = EnsureOwnedPath(path);
        var attributes = GetAttributes(fullPath);
        if (attributes is not null)
        {
            if ((attributes.Value & FileAttributes.Directory) != 0)
                throw new UnauthorizedAccessException("Dosya yolu yerine klasör kullanılamaz.");
            if (!ownedFiles.Contains(fullPath))
                throw new InvalidOperationException("Testin oluşturmadığı mevcut dosya kullanılamaz.");
        }
        else if (mustExist) throw new FileNotFoundException("Test dosyası bulunamadı.", fullPath);
        return fullPath;
    }

    public DirectoryInfo CreateDirectory(string path)
    {
        string fullPath = EnsureOwnedPath(path);
        if (string.Equals(fullPath, Root, StringComparison.OrdinalIgnoreCase)) return new DirectoryInfo(Root);
        string current = Root;
        foreach (string segment in Path.GetRelativePath(Root, fullPath).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            EnsureOwnedPath(current);
            if (GetAttributes(current) is not null && !ownedDirectories.Contains(current))
                throw new InvalidOperationException("Var olan ve teste ait olmayan klasör kullanılamaz.");
            Directory.CreateDirectory(current);
            RejectLinks(current);
            ownedDirectories.Add(current);
        }
        return new DirectoryInfo(fullPath);
    }

    // Mevcut dosyayı açıp kısaltmaz. Hard link hedefindeki içeriğe yazılmaz.
    public void WriteAllText(string path, string text)
        => WriteArtifact(path, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true);
            writer.Write(text);
        });

    public void WriteAllBytes(string path, byte[] bytes) => WriteArtifact(path, stream => stream.Write(bytes));

    public void WriteArtifact(string path, Action<Stream> write)
    {
        string destination = CheckFile(path);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".fixture";
        WriteNew(temporary, write);
        try { ReplaceFile(temporary, destination); }
        finally { DeleteIfExists(temporary); }
    }

    private void WriteNew(string path, Action<Stream> write)
    {
        string fullPath = EnsureOwnedPath(path);
        // CreateNew başarısızsa yabancı girdiye dokunulmaz ve temizlik yapılmaz.
        using var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        ownedFiles.Add(fullPath);
        try { write(stream); }
        catch
        {
            stream.Dispose();
            DeleteIfExists(fullPath);
            throw;
        }
    }

    public void ReplaceFile(string source, string destination)
    {
        string from = CheckFile(source, mustExist: true);
        string to = CheckFile(destination);
        // Her iki yol da işlemden hemen önce tekrar kontrol edilir.
        EnsureOwnedPath(from);
        EnsureOwnedPath(to);
        File.Move(from, to, true);
        ownedFiles.Remove(from);
        ownedFiles.Add(to);
    }

    public string ReadAllText(string path) => File.ReadAllText(CheckFile(path, mustExist: true));
    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(CheckFile(path, mustExist: true));
    public bool FileExists(string path) => GetAttributes(CheckFile(path)) is not null;
    public bool DirectoryExists(string path)
    {
        string fullPath = EnsureOwnedPath(path);
        if (GetAttributes(fullPath) is not { } attributes) return false;
        if (!ownedDirectories.Contains(fullPath)) throw new InvalidOperationException("Klasör teste ait değil.");
        return (attributes & FileAttributes.Directory) != 0;
    }
    public DateTime GetLastWriteTime(string path) => File.GetLastWriteTime(CheckFile(path, mustExist: true));

    public void SetAttributes(string path, FileAttributes attributes)
    {
        EnsureOwnedPath(path);
        throw new NotSupportedException("Bağlantı kimliği doğrulanamadığı için mevcut girdinin öznitelikleri değiştirilemez.");
    }

    public void ChangeDirectoryAccess(string path)
    {
        EnsureOwnedPath(path);
        throw new NotSupportedException("Klasör kimliği atomik doğrulanamadığı için gerçek erişim izinleri değiştirilmez.");
    }

    public FileAttributes ReadAttributes(string path)
    {
        string fullPath = EnsureOwnedPath(path);
        if (!ownedFiles.Contains(fullPath) && !ownedDirectories.Contains(fullPath))
            throw new InvalidOperationException("Öznitelikleri okunacak girdi teste ait değil.");
        return File.GetAttributes(fullPath);
    }

    public IEnumerable<string> EnumerateFiles(string folder, string pattern)
    {
        string fullPath = EnsureOwnedPath(folder);
        if (pattern.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, ':']) >= 0 || pattern.Contains(".."))
            throw new InvalidOperationException("Arama deseni klasör sınırını değiştiremez.");
        if (!ownedDirectories.Contains(fullPath)) throw new InvalidOperationException("Klasör teste ait değil.");
        return Directory.EnumerateFiles(fullPath, pattern).Select(path => CheckFile(path, mustExist: true)).ToArray();
    }

    public IEnumerable<string> EnumerateEntries(string folder)
    {
        string fullPath = EnsureOwnedPath(folder);
        if (!ownedDirectories.Contains(fullPath)) throw new InvalidOperationException("Klasör teste ait değil.");
        return Directory.EnumerateFileSystemEntries(fullPath).Select(path => EnsureOwnedPath(path)).ToArray();
    }

    public FileStream OpenExclusiveRead(string path) => new(CheckFile(path, mustExist: true), FileMode.Open, FileAccess.Read, FileShare.None);
    public void RenameFile(string source, string destination)
    {
        string from = CheckFile(source, mustExist: true);
        string to = CheckFile(destination);
        if (GetAttributes(to) is not null) throw new IOException("Test rename hedefi zaten var; üzerine yazılmaz.");
        File.Move(EnsureOwnedPath(from), EnsureOwnedPath(to), overwrite: false);
        ownedFiles.Remove(from); ownedFiles.Add(to);
    }
    public void DeleteFile(string path)
    {
        string fullPath = CheckFile(path);
        if (!ownedFiles.Contains(fullPath))
            throw new InvalidOperationException("Yalnızca bu testin oluşturduğu dosyanın dizin girdisi silinebilir.");
        // Hard link varsa yalnızca bu girdiyi kaldırır; diğer linkteki içerik değiştirilmez.
        File.Delete(EnsureOwnedPath(fullPath));
        ownedFiles.Remove(fullPath);
    }
    private void DeleteIfExists(string path)
    {
        string fullPath = CheckFile(path);
        if (GetAttributes(fullPath) is not null) DeleteFile(fullPath);
    }

    public IRuleRepository RuleRepository(string path)
        => new JsonRuleRepository(EnsureOwnedPath(path), CreateJsonFileStore());

    public IJsonFileStore CreateJsonFileStore() => new WorkspaceJsonFileStore(this);

    public IFileMoveStore CreateMoveStore() => new WorkspaceMoveStore(this);

    private readonly HashSet<string> historyLeases = new(StringComparer.OrdinalIgnoreCase);
    public string HistoryPath(string name)
    {
        if (Path.GetFileName(name) != name) throw new InvalidOperationException("Geçmiş adı klasör içeremez.");
        // Kaynak atası üzerinde tutulan READ dizin kilidi JSON rename'iyle çakışır.
        // Üretimdeki uygulama verisi gibi, kaynaklardan ayrı bir alt dizin kullan.
        string folder = CreateDirectory(Path.Combine(Root, "history-store")).FullName;
        return EnsureOwnedPath(Path.Combine(folder, name));
    }
    public IFileHistoryRepository HistoryRepository(string? path = null)
    {
        string owned = EnsureOwnedPath(path ?? HistoryPath("history.json"));
        return new JsonFileHistoryRepository(owned, CreateJsonFileStore(), () =>
        {
            EnsureOwnedPath(owned);
            lock (historyLeases)
                if (!historyLeases.Add(owned)) throw new IOException("Test geçmiş oturumu zaten açık.");
            return new HistoryLease(() => { lock (historyLeases) historyLeases.Remove(owned); });
        });
    }

    private sealed class HistoryLease(Action release) : IDisposable
    {
        private bool disposed;
        public void Dispose() { if (!disposed) { disposed = true; release(); } }
    }

    private sealed class WorkspaceMoveStore(TestWorkspace workspace) : IFileMoveStore
    {
        public FileAttributes? GetAttributes(string path)
        {
            string fullPath = Path.GetFullPath(path);
            if (string.Equals(fullPath, workspace.Root, StringComparison.OrdinalIgnoreCase)
                || PreviewPathService.IsInside(fullPath, workspace.Root))
            {
                workspace.EnsureOwnedPath(fullPath);
                var attributes = TestWorkspace.GetAttributes(fullPath);
                if (attributes is not null && !workspace.ownedFiles.Contains(fullPath) && !workspace.ownedDirectories.Contains(fullPath))
                    throw new InvalidOperationException("Taşıma testi oluşturmadığı girdiye erişemez.");
                return attributes;
            }
            // Yol zinciri kontrolünde yalnızca kökün üst dizinlerinin metadata'sı okunabilir.
            if (PreviewPathService.IsInside(workspace.Root, fullPath)) return TestWorkspace.GetAttributes(fullPath);
            throw new InvalidOperationException("Taşıma testinin kökü dışındaki yola erişimi engellendi.");
        }

        public bool IsLocalFixedDrive(string root)
            => string.Equals(root, Path.GetPathRoot(workspace.Root), StringComparison.OrdinalIgnoreCase)
                && new FileMoveStore().IsLocalFixedDrive(root);

        public IVerifiedFileMove OpenVerifiedMove(string source, string destination, string sourceFolder,
            FileSnapshot expected, CancellationToken token)
        {
            string from = workspace.CheckFile(source, mustExist: true);
            string to = workspace.CheckFile(destination);
            workspace.EnsureOwnedPath(sourceFolder);
            var operation = new FileMoveStore().OpenVerifiedMove(from, to, sourceFolder, expected, token);
            return new WorkspaceMove(workspace, operation, from, to);
        }

        private sealed class WorkspaceMove(TestWorkspace workspace, IVerifiedFileMove inner, string source, string destination) : IVerifiedFileMove
        {
            public bool IsCommitted => inner.IsCommitted;
            public FileSnapshot CaptureCommittedSnapshot()
            {
                workspace.CheckFile(destination, mustExist: true);
                return inner.CaptureCommittedSnapshot();
            }
            public void RequireDestinationPhysicalPath(string expectedPath) => inner.RequireDestinationPhysicalPath(expectedPath);
            public void EnsureDestinationFolder(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                workspace.CheckFile(source, mustExist: true);
                workspace.CheckFile(destination);
                workspace.CreateDirectory(Path.GetDirectoryName(destination)!);
                inner.EnsureDestinationFolder(token);
            }

            public void Commit(CancellationToken token, Action? beforeRename = null)
            {
                workspace.CheckFile(source, mustExist: true);
                workspace.CheckFile(destination);
                inner.Commit(token, beforeRename);
                // Başarılı rename sonrasında başka I/O veya iptal kontrolü yapılmaz.
                workspace.ownedFiles.Remove(source);
                workspace.ownedFiles.Add(destination);
            }
            public void Dispose() => inner.Dispose();
        }
    }

    private sealed class WorkspaceJsonFileStore(TestWorkspace workspace) : IJsonFileStore
    {
        public string ReadAllText(string path) => workspace.ReadAllText(path);
        public void CreateDirectory(string path) => workspace.CreateDirectory(path);
        public void WriteNewText(string path, string contents) => workspace.WriteNew(path, stream =>
        {
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true))
                writer.Write(contents);
            ((FileStream)stream).Flush(flushToDisk: true);
        });
        public void ReplaceFile(string source, string destination) => workspace.ReplaceFile(source, destination);
        public void DeleteIfExists(string path) => workspace.DeleteIfExists(path);
    }
}
