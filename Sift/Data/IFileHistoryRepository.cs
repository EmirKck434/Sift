using Sift.Models;

namespace Sift.Data;

public interface IFileHistoryRepository
{
    // Kilit, okuma-doğrulama-yazma ve dosya işlemi boyunca aynı oturumda tutulur.
    IFileHistorySession Open();
}

public interface IFileHistorySession : IDisposable
{
    IReadOnlyList<FileHistoryEntry> Entries { get; }
    void Save(FileHistoryEntry entry);
}
