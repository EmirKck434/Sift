using System.Security;
using System.Security.Cryptography;
using Sift.Models;
using Sift.Data;
using System.Text.Json;

namespace Sift.Services;

public sealed class FileMoveService
{
    private readonly IFileMoveStore store;
    private readonly FileOperationCoordinator coordinator;
    public IFileHistoryRepository History { get; }
    public FileOperationCoordinator Coordinator => coordinator;
    public FileMoveService(IFileMoveStore? store = null, IFileHistoryRepository? history = null,
        FileOperationCoordinator? coordinator = null)
    {
        this.store = store ?? new FileMoveStore();
        History = history ?? new JsonFileHistoryRepository();
        this.coordinator = coordinator ?? FileOperationCoordinator.Shared;
    }

    public FileMoveResult Execute(FileMoveRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Items);
        // Çağıran UI onayı/güncelliği sağlar; servis diski ayrıca yeniden kontrol eder.
        var plan = request.Items.ToArray();
        if (!request.IsConfirmed || !request.IsPreviewCurrent)
            return new FileMoveResult(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped,
                !request.IsConfirmed ? "No user confirmation. No action was taken." : "The preview is out of date. No action was taken.")).ToArray());

        if (!Enum.IsDefined(request.Origin) || (request.Origin == MoveOrigin.Manual && request.AutomaticAuthorization is not null)
            || (request.Origin == MoveOrigin.Automatic && request.AutomaticAuthorization is null))
            return new(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped, "No valid operation or Auto Organize session authorization.")).ToArray());
        if (cancellationToken.IsCancellationRequested)
            return new(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped, "Operation stopped.")).ToArray(), true);
        if (request.Origin == MoveOrigin.Manual) coordinator.StopAutomatic();
        IDisposable operationLease;
        try { operationLease = coordinator.Enter(cancellationToken); }
        catch (OperationCanceledException)
        { return new(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped, "Stopped while waiting for another file operation.")).ToArray(), true); }
        using var coordinatedOperation = operationLease;
        if (request.Origin == MoveOrigin.Manual) coordinator.StopAutomatic();
        try { request.AutomaticAuthorization?.Claim(request.SourceFolder, plan); }
        catch (OperationCanceledException ex)
        { return new(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped, ex.Message)).ToArray(), true); }

        var candidates = plan.Where(p => p.Status == PreviewStatus.Planned).ToList();
        if (cancellationToken.IsCancellationRequested || candidates.Count == 0)
            return new FileMoveResult(plan.Select(p => new FileMoveItem(p, FileMoveStatus.Skipped,
                "The operation was stopped, or there are no eligible files to move.")).ToArray(), cancellationToken.IsCancellationRequested);
        IFileHistorySession session;
        try { session = History.Open(); }
        catch (Exception ex) when (IsHistoryError(ex))
        {
            return new FileMoveResult(plan.Select(p => new FileMoveItem(p,
                p.Status == PreviewStatus.Planned ? FileMoveStatus.Failed : FileMoveStatus.Skipped,
                "Unable to read or lock history. No files were moved; existing history is preserved. " + ex.Message)).ToArray(), StopReason: FileMoveStopReason.HistoryUnavailable);
        }
        using var historyLease = session;
        Guid batchId = Guid.NewGuid();
        bool historyBlocked = false;
        FileMoveStopReason stopReason = FileMoveStopReason.None;
        bool authorizationCancelled = false;
        var duplicateSources = Duplicates(candidates.Select(p => p.SourcePath));
        var duplicateDestinations = Duplicates(candidates.Select(p => p.DestinationPath));
        var plannedSources = candidates.Select(p => PathKey(p.SourcePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = new List<FileMoveItem>();
        foreach (var item in plan)
        {
            if (item.Status != PreviewStatus.Planned)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped, "The preview status does not allow a move: " + item.StatusText));
                continue;
            }
            if (historyBlocked || cancellationToken.IsCancellationRequested)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped,
                    historyBlocked ? "Remaining moves stopped because history could not be verified or saved." : "The operation was stopped. This file was not moved."));
                continue;
            }
            string stage = "Checking source and destination paths";
            FileHistoryEntry? entry = null;
            IVerifiedFileMove? active = null;
            bool writingHistory = false;
            bool finalVerificationCompleted = false;
            bool finalHistorySaved = false;
            try
            {
                if (duplicateSources.Contains(PathKey(item.SourcePath)) || duplicateDestinations.Contains(PathKey(item.DestinationPath)))
                    throw new MoveRejectedException("The plan contains a duplicate source or destination path. Generate a new preview.");
                request.AutomaticAuthorization?.Validate();
                var paths = ValidatePaths(request.SourceFolder, item);
                if (plannedSources.Contains(paths.Destination))
                    throw new MoveRejectedException("The destination is another source file in the approved plan. Chained moves are not allowed.");
                VerifySourceAttributes(paths.Source);
                EnsureDestinationAbsent(paths.Destination);
                stage = "Checking the source file and physical paths";
                using var operation = store.OpenVerifiedMove(paths.Source, paths.Destination,
                    LocalFolder(request.SourceFolder), item.SourceSnapshot!, cancellationToken);
                active = operation;
                entry = new FileHistoryEntry
                {
                    BatchId = batchId, SourceFolder = LocalFolder(request.SourceFolder), OriginalPath = paths.Source,
                    MovedPath = paths.Destination, FileName = item.FileName, RuleId = item.RuleId!.Value,
                    RuleName = item.RuleName, Before = item.SourceSnapshot!, State = FileHistoryState.MovePending,
                    Origin = request.Origin, AutomaticSessionId = request.AutomaticAuthorization?.SessionId,
                    Detail = "Verified and move intent recorded. Completion has not yet been confirmed."
                };
                writingHistory = true;
                session.Save(entry); // Kalıcı kayıt başarısızsa rename'e ulaşılamaz.
                writingHistory = false;
                stage = "Preparing the destination folder";
                operation.EnsureDestinationFolder(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                stage = "Final verification or move";
                operation.Commit(cancellationToken, request.AutomaticAuthorization is { } authorization ? authorization.Validate : null);
                var after = operation.CaptureCommittedSnapshot();
                if (!SameObjectAndContents(entry.Before, after))
                    throw new IOException("The file's identity or contents after the move do not match the original record.");
                finalVerificationCompleted = true;
                writingHistory = true;
                session.Save(entry with { After = after, State = FileHistoryState.Moved, UpdatedUtc = DateTime.UtcNow,
                    Detail = "The file was moved. Its identity and contents were verified through the open handle." });
                writingHistory = false;
                finalHistorySaved = true;
                results.Add(new FileMoveItem(item, FileMoveStatus.Moved, "File moved to the destination. Nothing was overwritten; history was saved.", entry.Id,
                    FileMoveCompletion.Verified));
            }
            catch (Exception ex) when (active?.IsCommitted == true)
            {
                historyBlocked = true;
                stopReason = FileMoveStopReason.VerificationIncomplete;
                var completion = finalHistorySaved ? FileMoveCompletion.Unknown
                    : finalVerificationCompleted ? FileMoveCompletion.HistoryIncomplete : FileMoveCompletion.VerificationIncomplete;
                string detail = completion switch
                {
                    FileMoveCompletion.HistoryIncomplete => "The file was moved and its identity and SHA-256 were verified, but the final history record could not be saved.",
                    FileMoveCompletion.VerificationIncomplete => "The file was moved, but its final identity and SHA-256 verification did not complete successfully.",
                    _ => "The file was moved, but operation cleanup did not complete successfully."
                };
                // Dispose can fail after the success row was added; retain one result per file.
                if (results.Count > 0 && ReferenceEquals(results[^1].Plan, item)) results.RemoveAt(results.Count - 1);
                results.Add(new FileMoveItem(item, FileMoveStatus.Moved,
                    detail + " Undo availability is not confirmed. Open History / Undo for review before taking further action. " + ex.Message,
                    entry?.Id, completion));
            }
            catch (Exception ex) when (writingHistory && IsHistoryError(ex))
            {
                historyBlocked = true;
                stopReason = FileMoveStopReason.HistoryWriteFailed;
                results.Add(new FileMoveItem(item, FileMoveStatus.Failed,
                    "The history record could not be saved before the move. This file was not moved. " + ex.Message));
            }
            catch (MoveRejectedException ex)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped, ex.Message));
            }
            catch (OperationCanceledException)
            {
                authorizationCancelled = true;
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped, "The operation was stopped. This file was not moved."));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped,
                    "Source, destination or preview validation failed. Generate a new preview. " + ex.Message));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Skipped, "Unable to verify the path: " + ex.Message));
            }
            catch (Exception ex) when (IsHistoryError(ex))
            {
                results.Add(new FileMoveItem(item, FileMoveStatus.Failed,
                    $"Unable to complete the move. Stage: {stage}.\n" + ex.Message));
            }
            if (entry is not null && results[^1].Status != FileMoveStatus.Moved && !historyBlocked)
            {
                try { session.Save(entry with { State = FileHistoryState.MoveFailed, UpdatedUtc = DateTime.UtcNow, Detail = results[^1].Detail }); }
                catch (Exception ex) when (IsHistoryError(ex))
                {
                    historyBlocked = true;
                    stopReason = FileMoveStopReason.HistoryWriteFailed;
                    results[^1] = results[^1] with { Detail = results[^1].Detail + " History status could not be finalized: " + ex.Message };
                }
            }
        }
        return new FileMoveResult(results, cancellationToken.IsCancellationRequested || authorizationCancelled, stopReason);
    }

    private (string Source, string Folder, string Destination) ValidatePaths(string sourceFolder, PreviewItem item)
    {
        string root = LocalFolder(sourceFolder);
        if (string.Equals(root, Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase))
            throw new MoveRejectedException("A drive root cannot be used as the source. Choose a specific folder.");
        if (!Path.IsPathFullyQualified(item.SourcePath)) throw new MoveRejectedException("The source path is not fully qualified.");
        string source = Path.GetFullPath(item.SourcePath);
        string folder = LocalFolder(item.TargetFolder);
        if (!PreviewPathService.IsInside(source, root)) throw new MoveRejectedException("The source file is outside the selected folder.");
        if (string.IsNullOrWhiteSpace(item.FileName) || item.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !string.Equals(Path.GetFileName(source), item.FileName, StringComparison.OrdinalIgnoreCase))
            throw new MoveRejectedException("The source file name does not match the preview.");
        // Klasör normalizasyonu dosya adının DOS aygıtı/son nokta gibi belirsizliklerini de reddeder.
        PreviewPathService.NormalizeFolder(source);
        string destination = Path.Combine(folder, item.FileName);
        if (!Path.IsPathFullyQualified(item.DestinationPath)
            || !string.Equals(destination, Path.GetFullPath(item.DestinationPath), StringComparison.OrdinalIgnoreCase))
            throw new MoveRejectedException("The destination path does not match the approved folder and file name.");
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new MoveRejectedException("Source and destination are the same. The file was not moved.");
        if (item.RuleId is null || item.RuleId == Guid.Empty || item.SourceSnapshot?.Identity is null)
            throw new MoveRejectedException("Source verification information is missing from the preview. Generate a new preview.");
        RejectProtectedPath(source);
        RejectProtectedPath(folder);
        if (string.Equals(folder, Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase))
            throw new MoveRejectedException("A drive root cannot be used as the destination folder.");
        if (source.Contains('~') || folder.Contains('~') || root.Contains('~') || source.Length > 240 || destination.Length > 240)
            throw new MoveRejectedException("Short-name aliases (~) and paths longer than 240 characters are not supported.");
        string sourceDrive = Path.GetPathRoot(source)!;
        string targetDrive = Path.GetPathRoot(destination)!;
        if (!string.Equals(sourceDrive, targetDrive, StringComparison.OrdinalIgnoreCase) || !store.IsLocalFixedDrive(sourceDrive))
            throw new MoveRejectedException("Moves are supported only within the same local fixed drive. Network paths, removable drives and cross-drive moves are not supported.");
        CheckFolderChain(root, requireExisting: true);
        CheckFolderChain(Path.GetDirectoryName(source)!, requireExisting: true);
        CheckFolderChain(folder, requireExisting: false);
        return (source, folder, destination);
    }

    private static string LocalFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new MoveRejectedException("A source or destination folder has not been specified.");
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw new MoveRejectedException("Network and device paths are not supported for moves.");
        string folder = PreviewPathService.NormalizeFolder(path);
        if (folder.StartsWith(@"\\", StringComparison.Ordinal)) throw new MoveRejectedException("Network and device paths are not supported for moves.");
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
                throw new MoveRejectedException("Moves in Windows, program or Sift application/data folders are not allowed.");
        }
        if (path.Split(Path.DirectorySeparatorChar).Any(part => part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
            || part.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)))
            throw new MoveRejectedException("The source or destination folder is used by the system and cannot be used.");
    }

    private void CheckFolderChain(string folder, bool requireExisting)
    {
        for (string? current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            var attributes = store.GetAttributes(current);
            if (attributes is null)
            {
                if (requireExisting) throw new MoveRejectedException("The source or destination folder no longer exists.");
                continue;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                throw new MoveRejectedException("The folder path contains a link, junction, mount point or an entry that is not a regular folder.");
        }
    }

    private void VerifySourceAttributes(string source)
    {
        var attributes = store.GetAttributes(source);
        if (attributes is null) throw new MoveRejectedException("The source file no longer exists.");
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.ReadOnly)) != 0)
            throw new MoveRejectedException("The source is not a regular writable file. Folders, links, system files and read-only files are skipped.");
    }

    private void EnsureDestinationAbsent(string destination)
    {
        if (store.GetAttributes(destination) is not null)
            throw new MoveRejectedException("A file or folder with this name already exists at the destination. Nothing was overwritten.");
    }

    private static string PathKey(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return path; }
    }
    private static HashSet<string> Duplicates(IEnumerable<string> paths) => paths.Select(PathKey)
        .GroupBy(p => p, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private sealed class MoveRejectedException(string message) : Exception(message) { }

    internal static bool IsHistoryError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or SecurityException or JsonException or ArgumentException or NotSupportedException or CryptographicException;

    internal static bool SameObjectAndContents(FileSnapshot before, FileSnapshot after)
        => before.Identity is not null && after.Identity is not null
            && before == (after with { Identity = after.Identity with { PhysicalPath = before.Identity.PhysicalPath } });

    internal (FileUndoItem Result, bool Stop) UndoOne(FileHistoryEntry entry, IFileHistorySession session, CancellationToken token)
    {
        IVerifiedFileMove? active = null;
        bool writingHistory = false;
        try
        {
            token.ThrowIfCancellationRequested();
            var plan = new PreviewItem
            {
                FileName = entry.FileName, SourcePath = entry.MovedPath, DestinationPath = entry.OriginalPath,
                TargetFolder = Path.GetDirectoryName(entry.OriginalPath)!, SourceSnapshot = entry.After,
                RuleId = entry.RuleId, RuleName = entry.RuleName, Status = PreviewStatus.Planned
            };
            var paths = ValidatePaths(Path.GetDirectoryName(entry.MovedPath)!, plan);
            if (store.GetAttributes(paths.Folder) is null)
                throw new MoveRejectedException("The original parent folder is missing. Undo was not performed; the folder was not created automatically.");
            CheckFolderChain(paths.Folder, requireExisting: true); // Eski klasör otomatik yeniden oluşturulmaz.
            VerifySourceAttributes(paths.Source);
            EnsureDestinationAbsent(paths.Destination);
            using var operation = store.OpenVerifiedMove(paths.Source, paths.Destination,
                Path.GetDirectoryName(paths.Source)!, entry.After!, token);
            active = operation;
            operation.RequireDestinationPhysicalPath(entry.Before.Identity!.PhysicalPath);
            writingHistory = true;
            session.Save(entry with { State = FileHistoryState.UndoPending, UpdatedUtc = DateTime.UtcNow,
                Detail = "Undo intent recorded. Completion has not yet been verified." });
            writingHistory = false;
            token.ThrowIfCancellationRequested();
            operation.Commit(token);
            var restored = operation.CaptureCommittedSnapshot();
            if (restored != entry.Before) throw new IOException("The restored file could not be verified against the original snapshot.");
            writingHistory = true;
            session.Save(entry with { State = FileHistoryState.Undone, UpdatedUtc = DateTime.UtcNow, Detail = "The file was restored to its original location and verified." });
            return (new(entry.Id, entry.FileName, FileUndoStatus.Undone, "Restored to the original location. Nothing was overwritten."), false);
        }
        catch (Exception ex) when (active?.IsCommitted == true)
        {
            return (new(entry.Id, entry.FileName, FileUndoStatus.Undone,
                "The file was restored, but final verification or history saving did not complete. Reload history and check both locations. " + ex.Message), true);
        }
        catch (Exception ex) when (ex is MoveRejectedException or OperationCanceledException || IsHistoryError(ex))
        {
            var status = writingHistory || ex is IOException and not FileNotFoundException and not DirectoryNotFoundException
                ? FileUndoStatus.Failed : FileUndoStatus.Skipped;
            string detail = "Undo was not performed. " + ex.Message;
            if (!writingHistory)
            {
                try { session.Save(entry with { UpdatedUtc = DateTime.UtcNow, Detail = detail }); }
                catch (Exception error) when (IsHistoryError(error))
                { return (new(entry.Id, entry.FileName, status, detail + " Unable to update history: " + error.Message), true); }
            }
            return (new(entry.Id, entry.FileName, status, detail), writingHistory);
        }
    }
}
