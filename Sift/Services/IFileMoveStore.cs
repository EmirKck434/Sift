using Sift.Models;

namespace Sift.Services;

// Testlerde bütün mutasyonlar TestWorkspace üzerinden yürütülür.
public interface IFileMoveStore
{
    FileAttributes? GetAttributes(string path);
    bool IsLocalFixedDrive(string root);
    IVerifiedFileMove OpenVerifiedMove(string source, string destination, string sourceFolder,
        FileSnapshot expected, CancellationToken cancellationToken);
}

// Doğrulanan kaynak ve üst klasör tanıtıcıları Commit tamamlanana kadar açık tutulur.
public interface IVerifiedFileMove : IDisposable
{
    void EnsureDestinationFolder(CancellationToken cancellationToken);
    void Commit(CancellationToken cancellationToken, Action? beforeRename = null);
    bool IsCommitted { get; }
    FileSnapshot CaptureCommittedSnapshot();
    void RequireDestinationPhysicalPath(string expectedPath);
}
