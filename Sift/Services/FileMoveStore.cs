using Microsoft.Win32.SafeHandles;
using Sift.Models;

namespace Sift.Services;

public sealed class FileMoveStore : IFileMoveStore
{
    public FileAttributes? GetAttributes(string path) => PreviewPathService.GetAttributesIfPresent(path);
    public bool IsLocalFixedDrive(string root)
    {
        var drive = new DriveInfo(root);
        return drive.IsReady && drive.DriveType == DriveType.Fixed && drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase);
    }

    public IVerifiedFileMove OpenVerifiedMove(string source, string destination, string sourceFolder,
        FileSnapshot expected, CancellationToken cancellationToken)
        => new VerifiedMove(source, destination, sourceFolder, expected, cancellationToken);

    private sealed class VerifiedMove : IVerifiedFileMove
    {
        private readonly string source;
        private readonly string destination;
        private readonly FileSnapshot expected;
        private readonly WindowsFileSafety.DirectoryChain sourceParents;
        private readonly WindowsFileSafety.DirectoryChain targetParents;
        private readonly SafeFileHandle sourceHandle;
        private bool committed;
        public bool IsCommitted => committed;

        public VerifiedMove(string source, string destination, string sourceFolder, FileSnapshot expected, CancellationToken token)
        {
            this.source = source;
            this.destination = destination;
            this.expected = expected;
            if (expected.Identity is null) throw new NotSupportedException("The preview does not contain a physical file identity.");
            token.ThrowIfCancellationRequested();
            sourceParents = WindowsFileSafety.LockDirectories(Path.GetDirectoryName(source)!, allowMissing: false);
            try
            {
                targetParents = WindowsFileSafety.LockDirectories(Path.GetDirectoryName(destination)!, allowMissing: true, moveTarget: true);
                try
                {
                    using var selected = WindowsFileSafety.LockDirectories(sourceFolder, allowMissing: false);
                    sourceHandle = WindowsFileSafety.OpenFile(source, forMove: true);
                    try
                    {
                        if (WindowsFileSafety.Identity(sourceHandle, source) != expected.Identity)
                            throw new FileNotFoundException("The open source file's physical identity does not match the preview.");
                        var actual = FileSnapshotService.Capture(sourceHandle, source, token, sourceParents.Last.PhysicalPath);
                        if (actual != expected) throw new FileNotFoundException("The source file's identity or contents have changed since the preview.");
                        if ((actual.Attributes & (FileAttributes.System | FileAttributes.ReadOnly)) != 0)
                            throw new NotSupportedException("System or read-only source files cannot be moved.");
                        if (!WindowsFileSafety.SameParent(actual.Identity!.PhysicalPath, sourceParents.Last.PhysicalPath)
                            || !WindowsFileSafety.IsWithin(actual.Identity.PhysicalPath, selected.Last.PhysicalPath))
                            throw new NotSupportedException("The source could not be physically verified within the selected folder.");
                        if (selected.Last.PhysicalPath.Equals(WindowsFileSafety.Volume(actual.Identity.PhysicalPath), StringComparison.Ordinal)
                            || (targetParents.Missing.Count == 0 && targetParents.Last.PhysicalPath.Equals(
                                WindowsFileSafety.Volume(targetParents.Last.PhysicalPath), StringComparison.Ordinal)))
                            throw new NotSupportedException("A physical volume root cannot be used as a source or destination folder.");
                        string target = ProjectedTarget();
                        if (!WindowsFileSafety.Volume(actual.Identity.PhysicalPath).Equals(WindowsFileSafety.Volume(target), StringComparison.Ordinal))
                            throw new NotSupportedException("Moves between different physical volumes are not supported.");
                        RejectProtectedPhysical(actual.Identity.PhysicalPath);
                        RejectProtectedPhysical(target);
                        if (GetAttributesIfPresent(destination) is not null)
                            throw new FileNotFoundException("The destination already exists. Nothing was overwritten.");
                    }
                    catch { sourceHandle.Dispose(); throw; }
                }
                catch { targetParents.Dispose(); throw; }
            }
            catch { sourceParents.Dispose(); throw; }
        }

        private string ProjectedTarget()
        {
            string physical = targetParents.Last.PhysicalPath;
            foreach (string missing in targetParents.Missing) physical += "\\" + Path.GetFileName(missing);
            return physical + "\\" + Path.GetFileName(destination);
        }

        public void RequireDestinationPhysicalPath(string expectedPath)
        {
            if (!ProjectedTarget().Equals(expectedPath, StringComparison.Ordinal))
                throw new IOException("The Undo destination's physical path does not match the original move record.");
        }

        private static void RejectProtectedPhysical(string physical)
        {
            if (physical.Split('\\').Any(part => part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
                || part.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)))
                throw new NotSupportedException("The physical path points to a protected system folder.");
            // Korunan köklerin kendisi de handle üzerinden çözülür. Çözülemiyorsa taşıma reddedilir.
            string[] folders =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                AppContext.BaseDirectory,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sift")
            ];
            foreach (string folder in folders.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string canonical = PreviewPathService.NormalizeFolder(folder);
                using var chain = WindowsFileSafety.LockDirectories(canonical, allowMissing: true);
                string protectedPath = chain.Last.PhysicalPath;
                foreach (string missing in chain.Missing) protectedPath += "\\" + Path.GetFileName(missing);
                if (physical.Equals(protectedPath, StringComparison.OrdinalIgnoreCase)
                    || physical.StartsWith(protectedPath + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new NotSupportedException("The physical path points to a protected Windows, program or Sift folder.");
            }
        }

        public void EnsureDestinationFolder(CancellationToken token)
        {
            foreach (string missing in targetParents.Missing.ToArray())
            {
                token.ThrowIfCancellationRequested();
                // Üst dizin zaten açık ve yeniden adlandırmaya/silmeye kapalıdır.
                string physicalChild = targetParents.Last.PhysicalPath + "\\" + Path.GetFileName(missing);
                Directory.CreateDirectory(physicalChild); // Sürücü harfi eşlemesi değişse bile doğrulanan hacim/üst dizin.
                bool finalTarget = missing.Equals(Path.GetDirectoryName(destination), StringComparison.Ordinal);
                var child = WindowsFileSafety.OpenDirectory(missing, moveTarget: finalTarget);
                if (!WindowsFileSafety.SameParent(child.PhysicalPath, targetParents.Last.PhysicalPath))
                {
                    child.Dispose();
                    throw new IOException("The created folder's physical parent path does not match.");
                }
                targetParents.Add(child);
            }
            targetParents.Missing.Clear();
        }

        public void Commit(CancellationToken token, Action? beforeRename = null)
        {
            if (committed || targetParents.Missing.Count != 0) throw new InvalidOperationException("The move session is not ready or has already been used.");
            if (FileSnapshotService.Capture(sourceHandle, source, token, sourceParents.Last.PhysicalPath) != expected)
                throw new FileNotFoundException("The open source file does not match the preview.");
            sourceParents.Validate();
            targetParents.Validate();
            string target = targetParents.Last.PhysicalPath + "\\" + Path.GetFileName(destination);
            if (!WindowsFileSafety.SameParent(expected.Identity!.PhysicalPath, sourceParents.Last.PhysicalPath)
                || !WindowsFileSafety.Volume(expected.Identity.PhysicalPath).Equals(WindowsFileSafety.Volume(target), StringComparison.Ordinal))
                throw new NotSupportedException("The physical source or destination could not be verified.");
            // Kaynak yeniden açılmaz. Hedef yolunu açık dizin handle'ından WindowsFileSafety türetir.
            beforeRename?.Invoke();
            token.ThrowIfCancellationRequested();
            WindowsFileSafety.Rename(sourceHandle, targetParents.Last, Path.GetFileName(destination), token);
            committed = true; // Başarıdan sonra iptal kontrolü yok: tamamlanan işlemi atlandı diye raporlamayız.
        }

        public void Dispose()
        {
            sourceHandle.Dispose();
            targetParents.Dispose();
            sourceParents.Dispose();
        }
        public FileSnapshot CaptureCommittedSnapshot()
        {
            if (!committed) throw new InvalidOperationException("The move has not completed yet.");
            return FileSnapshotService.Capture(sourceHandle, destination, CancellationToken.None, targetParents.Last.PhysicalPath);
        }
        private static FileAttributes? GetAttributesIfPresent(string path) => PreviewPathService.GetAttributesIfPresent(path);
    }
}
