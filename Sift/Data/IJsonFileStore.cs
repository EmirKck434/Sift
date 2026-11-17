namespace Sift.Data;

// JSON verisinin gerçek I/O sınırı; testlerde her işlem geçici kökle sınırlandırılır.
public interface IJsonFileStore
{
    string ReadAllText(string path);
    void CreateDirectory(string path);
    void WriteNewText(string path, string contents);
    void ReplaceFile(string source, string destination);
    void DeleteIfExists(string path);
}
