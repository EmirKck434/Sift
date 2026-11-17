using System.Text;
using Sift.Data;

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

    private sealed class WorkspaceJsonFileStore(TestWorkspace workspace) : IJsonFileStore
    {
        public string ReadAllText(string path) => workspace.ReadAllText(path);
        public void CreateDirectory(string path) => workspace.CreateDirectory(path);
        public void WriteNewText(string path, string contents) => workspace.WriteNew(path, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true);
            writer.Write(contents);
        });
        public void ReplaceFile(string source, string destination) => workspace.ReplaceFile(source, destination);
        public void DeleteIfExists(string path) => workspace.DeleteIfExists(path);
    }
}
