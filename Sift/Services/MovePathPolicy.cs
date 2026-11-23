using Sift.Models;

namespace Sift.Services;

// Read-only policy: no directory creation, moves, journal writes or recovery.
public sealed class MovePathPolicy(Func<string, FileAttributes?> attributes, Func<string, bool> isLocalFixedNtfs)
{
    public (string Source, string Folder, string Destination) ValidatePaths(string sourceFolder, PreviewItem item)
    {
        string root = LocalFolder(sourceFolder);
        if (string.Equals(root, Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("A drive root cannot be used as the source. Choose a specific folder.");
        if (!Path.IsPathFullyQualified(item.SourcePath)) throw new NotSupportedException("The source path is not fully qualified.");
        string source = Path.GetFullPath(item.SourcePath);
        string folder = LocalFolder(item.TargetFolder);
        if (!PreviewPathService.IsInside(source, root)) throw new NotSupportedException("The source file is outside the selected folder.");
        if (string.IsNullOrWhiteSpace(item.FileName) || item.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !string.Equals(Path.GetFileName(source), item.FileName, StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("The source file name does not match the preview.");
        PreviewPathService.NormalizeFolder(source);
        string destination = Path.Combine(folder, item.FileName);
        if (!Path.IsPathFullyQualified(item.DestinationPath)
            || !string.Equals(destination, Path.GetFullPath(item.DestinationPath), StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("The destination path does not match the approved folder and file name.");
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Source and destination are the same. The file was not moved.");
        if (item.RuleId is null || item.RuleId == Guid.Empty || item.SourceSnapshot?.Identity is null)
            throw new NotSupportedException("Source verification information is missing. Generate a new preview.");
        RejectProtectedPath(source);
        RejectProtectedPath(folder);
        if (string.Equals(folder, Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("A drive root cannot be used as the destination folder.");
        if (source.Contains('~') || folder.Contains('~') || root.Contains('~') || source.Length > 240 || destination.Length > 240)
            throw new NotSupportedException("Short-name aliases (~) and paths longer than 240 characters are not supported.");
        string sourceDrive = Path.GetPathRoot(source)!;
        if (!string.Equals(sourceDrive, Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase) || !isLocalFixedNtfs(sourceDrive))
            throw new NotSupportedException("Moves require the same local fixed NTFS drive. Cross-drive, network and removable destinations are not supported.");
        CheckFolderChain(root, requireExisting: true);
        CheckFolderChain(Path.GetDirectoryName(source)!, requireExisting: true);
        CheckFolderChain(folder, requireExisting: false);
        return (source, folder, destination);
    }

    internal static string LocalFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new NotSupportedException("A source or destination folder has not been specified.");
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw new NotSupportedException("Network and device paths are not supported for moves.");
        string folder = PreviewPathService.NormalizeFolder(path);
        if (folder.StartsWith(@"\\", StringComparison.Ordinal)) throw new NotSupportedException("Network and device paths are not supported for moves.");
        return folder;
    }

    internal static void RejectProtectedPath(string path)
    {
        string[] protectedFolders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.GetFullPath(AppContext.BaseDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sift")
        ];
        foreach (string candidate in protectedFolders.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) || PreviewPathService.IsInside(path, folder))
                throw new NotSupportedException("Moves in Windows, program or Sift application/data folders are not allowed.");
        }
        if (path.Split(Path.DirectorySeparatorChar).Any(part => part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
            || part.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)))
            throw new NotSupportedException("The source or destination folder is used by the system and cannot be used.");
    }

    public void CheckFolderChain(string folder, bool requireExisting)
    {
        for (string? current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            var value = attributes(current);
            if (value is null)
            {
                if (requireExisting) throw new NotSupportedException("The source or destination folder no longer exists.");
                continue;
            }
            if ((value & FileAttributes.ReparsePoint) != 0 || (value & FileAttributes.Directory) == 0)
                throw new NotSupportedException("The folder path contains a link, junction, mount point or an entry that is not a regular folder.");
        }
    }

    public void VerifySourceAttributes(string source)
    {
        var value = attributes(source);
        if (value is null) throw new NotSupportedException("The source file no longer exists.");
        if ((value & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.ReadOnly)) != 0)
            throw new NotSupportedException("The source is not a regular writable file. Folders, links, system files and read-only files are skipped.");
    }

    public void EnsureDestinationAbsent(string destination)
    {
        if (attributes(destination) is not null)
            throw new NotSupportedException("A file or folder with this name already exists at the destination. Nothing was overwritten.");
    }

    // Inputs must come from verified handles, not untrusted user-supplied paths.
    public static void ValidatePhysicalIdentity(FileSnapshot snapshot, string selectedFolder, string sourceParent,
        string destination, bool destinationIsVolumeRoot)
    {
        if (snapshot.Identity is not { FileId: not 0, LinkCount: 1 } identity)
            throw new NotSupportedException("A regular single-link file identity is required. Hard links are not supported.");
        if ((snapshot.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.ReadOnly)) != 0)
            throw new NotSupportedException("The source is not a regular writable file.");
        if (!WindowsFileSafety.SameParent(identity.PhysicalPath, sourceParent)
            || !WindowsFileSafety.IsWithin(identity.PhysicalPath, selectedFolder))
            throw new NotSupportedException("The source could not be physically verified within the selected folder.");
        if (selectedFolder.Equals(WindowsFileSafety.Volume(identity.PhysicalPath), StringComparison.Ordinal) || destinationIsVolumeRoot)
            throw new NotSupportedException("A physical volume root cannot be used as a source or destination folder.");
        if (!WindowsFileSafety.Volume(identity.PhysicalPath).Equals(WindowsFileSafety.Volume(destination), StringComparison.Ordinal))
            throw new NotSupportedException("Moves between different physical volumes are not supported.");
    }

    internal static string ProjectDestination(WindowsFileSafety.DirectoryChain parents, string fileName)
    {
        string physical = parents.Last.PhysicalPath;
        foreach (string missing in parents.Missing) physical += "\\" + Path.GetFileName(missing);
        return physical + "\\" + fileName;
    }

    internal static void RejectProtectedPhysical(string physical)
    {
        if (physical.Split('\\').Any(part => part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
            || part.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)))
            throw new NotSupportedException("The physical path points to a protected system folder.");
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
            using var chain = WindowsFileSafety.LockDirectories(PreviewPathService.NormalizeFolder(folder), allowMissing: true);
            string protectedPath = ProjectDestination(chain, "").TrimEnd('\\');
            if (physical.Equals(protectedPath, StringComparison.OrdinalIgnoreCase)
                || physical.StartsWith(protectedPath + "\\", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("The physical path points to a protected Windows, program or Sift folder.");
        }
    }

    public void CheckPreviewPhysicalPaths(string sourceFolder, PreviewItem item, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var selected = WindowsFileSafety.LockDirectories(LocalFolder(sourceFolder), allowMissing: false);
        using var source = WindowsFileSafety.LockDirectories(Path.GetDirectoryName(item.SourcePath)!, allowMissing: false);
        // Match Move's target sharing; the handle still requests only attributes/traverse access.
        using var target = WindowsFileSafety.LockDirectories(item.TargetFolder, allowMissing: true, moveTarget: true);
        string projected = ProjectDestination(target, item.FileName);
        ValidatePhysicalIdentity(item.SourceSnapshot!, selected.Last.PhysicalPath, source.Last.PhysicalPath, projected,
            target.Missing.Count == 0 && target.Last.PhysicalPath.Equals(WindowsFileSafety.Volume(target.Last.PhysicalPath), StringComparison.Ordinal));
        RejectProtectedPhysical(item.SourceSnapshot!.Identity!.PhysicalPath);
        RejectProtectedPhysical(projected);
        selected.Validate(); source.Validate(); target.Validate();
        token.ThrowIfCancellationRequested();
    }
}
