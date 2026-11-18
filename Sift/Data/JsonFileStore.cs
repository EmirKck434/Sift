using System.Text;

namespace Sift.Data;

public sealed class JsonFileStore(bool flushToDisk = false) : IJsonFileStore
{
    public string ReadAllText(string path) => File.ReadAllText(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public void WriteNewText(string path, string contents)
    {
        // Var olan bir geçici dosya (veya hard link) hiçbir zaman açılıp kısaltılmaz.
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true))
                writer.Write(contents);
            if (flushToDisk) stream.Flush(flushToDisk: true);
        }
        catch
        {
            stream.Dispose();
            File.Delete(path);
            throw;
        }
    }

    // Dizin girdisi değiştirilir; mevcut hedefin içeriği yerinde yazılmaz.
    public void ReplaceFile(string source, string destination) => File.Move(source, destination, true);
    public void DeleteIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }
}
