using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using Sift.Models;

namespace Sift.Services;

public sealed class FileSnapshotService
{
    public FileSnapshot Capture(string path, CancellationToken cancellationToken = default)
        => CapturePath(path, exclusive: false, cancellationToken);

    public FileSnapshot CaptureExclusive(string path, CancellationToken cancellationToken = default)
        => CapturePath(path, exclusive: true, cancellationToken);

    private static FileSnapshot CapturePath(string path, bool exclusive, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(path);
        using var parents = WindowsFileSafety.LockDirectories(Path.GetDirectoryName(fullPath)!, allowMissing: false, moveTarget: exclusive);
        using var handle = exclusive ? WindowsFileSafety.OpenExclusiveRead(fullPath) : WindowsFileSafety.OpenFile(fullPath, forMove: false);
        var snapshot = Capture(handle, fullPath, cancellationToken, parents.Last.PhysicalPath);
        if (!WindowsFileSafety.SameParent(snapshot.Identity!.PhysicalPath, parents.Last.PhysicalPath))
            throw new IOException("The source file's physical parent folder does not match.");
        parents.Validate();
        return snapshot;
    }

    // Hash, metadata ve kimlik aynı açık nesneden okunur; taşıma bu handle kapanmadan yapılır.
    internal static FileSnapshot Capture(SafeFileHandle handle, string path, CancellationToken cancellationToken, string expectedParent)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var identity = WindowsFileSafety.Identity(handle, path);
        if (!WindowsFileSafety.SameParent(identity.PhysicalPath, expectedParent))
            throw new IOException("A physical parent folder mismatch was detected before reading the file.");
        var before = WindowsFileSafety.Information(handle);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long offset = 0;
        int read;
        while ((read = RandomAccess.Read(handle, buffer, offset)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
            offset += read;
        }
        var after = WindowsFileSafety.Information(handle);
        if (offset != before.Length || before.Length != after.Length || before.Modified.Utc != after.Modified.Utc
            || before.Created.Utc != after.Created.Utc || before.Attributes != after.Attributes
            || identity != WindowsFileSafety.Identity(handle, path))
            throw new IOException("The file changed while it was being read. Generate a new preview.");
        return new FileSnapshot(before.Length, before.Modified.Utc, before.Created.Utc,
            Convert.ToHexString(hash.GetHashAndReset()), before.Attributes, identity);
    }
}
