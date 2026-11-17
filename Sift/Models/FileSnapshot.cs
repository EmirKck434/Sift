namespace Sift.Models;

public sealed record FileIdentity(string PhysicalPath, uint VolumeSerial, ulong FileId, uint LinkCount);

public sealed record FileSnapshot(long Length, DateTime LastWriteTimeUtc, DateTime CreationTimeUtc, string Sha256,
    FileAttributes Attributes, FileIdentity? Identity = null);
