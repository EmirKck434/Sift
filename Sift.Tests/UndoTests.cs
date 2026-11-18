using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static void TestUndo(string root)
    {
        (IFileHistoryRepository History, FileHistoryEntry Entry) Moved(string name = "undo.pdf")
        {
            var fixture = MoveFixture(root, name);
            var history = files.HistoryRepository(files.HistoryPath(Guid.NewGuid().ToString("N") + ".json"));
            var result = CreateMoveService(history: history).Execute(Approved(fixture.SourceFolder, fixture.Item));
            Check(result.MovedCount == 1, "Undo fixture moved through production service with journal");
            using var session = history.Open();
            return (history, session.Entries.Single());
        }
        FileUndoResult Undo(IFileHistoryRepository history, params Guid[] ids)
            => new FileUndoService(history, files.CreateMoveStore()).Execute(ids, true);
        FileHistoryEntry Reload(IFileHistoryRepository history)
        { using var session = history.Open(); return session.Entries.Single(); }
        void Recover(IFileHistoryRepository history)
        {
            using var session = history.Open();
            new FileHistoryRecoveryService(files.CreateMoveStore(), path =>
            {
                files.EnsureOwnedPath(path);
                Check(files.FileExists(path), "Recovery reads only an owned fixture");
                return new FileSnapshotService().Capture(path);
            }).Inspect(session);
        }

        var fixture = Moved();
        var entry = fixture.Entry;
        Check(entry.State == FileHistoryState.Moved && entry.After is not null && entry.Before.Identity is not null,
            "History roundtrip retains after snapshot and identity");
        string contents = files.ReadAllText(entry.MovedPath);
        var result = Undo(fixture.History, entry.Id);
        Check(result.UndoneCount == 1 && files.ReadAllText(entry.OriginalPath) == contents && !files.FileExists(entry.MovedPath), "Successful Undo preserves contents");
        Check(Reload(fixture.History).State == FileHistoryState.Undone, "Undo state persists after repository reload");
        Check(Undo(fixture.History, entry.Id).SkippedCount == 1, "Already undone record cannot execute twice");

        fixture = Moved("collision.pdf");
        files.WriteAllText(fixture.Entry.OriginalPath, "new original occupant");
        contents = files.ReadAllText(fixture.Entry.MovedPath);
        Check(Undo(fixture.History, fixture.Entry.Id).SkippedCount == 1, "Occupied original path skips Undo");
        Check(files.ReadAllText(fixture.Entry.OriginalPath) == "new original occupant" && files.ReadAllText(fixture.Entry.MovedPath) == contents, "Both collision contents preserved");

        fixture = Moved("changed.pdf");
        files.WriteAllText(fixture.Entry.MovedPath, "edited/replaced since move");
        Check(Undo(fixture.History, fixture.Entry.Id).SkippedCount == 1 && !files.FileExists(fixture.Entry.OriginalPath), "Changed identity/content rejects Undo");
        Check(files.ReadAllText(fixture.Entry.MovedPath) == "edited/replaced since move", "Edited file untouched");
        fixture = Moved("missing.pdf");
        files.DeleteFile(fixture.Entry.MovedPath);
        Check(Undo(fixture.History, fixture.Entry.Id).SkippedCount == 1, "Missing moved file skips Undo");

        fixture = Moved("no-confirm.pdf");
        var forbiddenHistory = new UnavailableHistoryRepository();
        result = new FileUndoService(forbiddenHistory, files.CreateMoveStore()).Execute([fixture.Entry.Id], false);
        Check(result.SkippedCount == 1 && forbiddenHistory.Opens == 0 && files.FileExists(fixture.Entry.MovedPath), "No confirmation causes no history/file I/O");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            result = new FileUndoService(forbiddenHistory, files.CreateMoveStore()).Execute([fixture.Entry.Id], true, cancelled.Token);
            Check(result.SkippedCount == 1 && forbiddenHistory.Opens == 0, "Pre-cancelled Undo performs no I/O");
        }
        var missingFolderStore = new MissingUndoFolderStore(files.CreateMoveStore(), Path.GetDirectoryName(fixture.Entry.OriginalPath)!);
        result = new FileUndoService(fixture.History, missingFolderStore).Execute([fixture.Entry.Id], true);
        Check(result.SkippedCount == 1 && files.FileExists(fixture.Entry.MovedPath), "Missing original folder refused without creation");

        var linked = new MoveStoreProbe(files.CreateMoveStore())
        {
            AttributesOverride = path => path.Equals(fixture.Entry.MovedPath, StringComparison.OrdinalIgnoreCase)
                ? FileAttributes.ReparsePoint : null
        };
        Check(new FileUndoService(fixture.History, linked).Execute([fixture.Entry.Id], true).SkippedCount == 1
            && linked.Moves == 0, "Undo rejects source reparse point before native move");
        linked = new MoveStoreProbe(files.CreateMoveStore())
        {
            AttributesOverride = path => path.Equals(Path.GetDirectoryName(fixture.Entry.OriginalPath), StringComparison.OrdinalIgnoreCase)
                ? FileAttributes.Directory | FileAttributes.ReparsePoint : null
        };
        Check(new FileUndoService(fixture.History, linked).Execute([fixture.Entry.Id], true).SkippedCount == 1
            && linked.Moves == 0, "Undo rejects original-folder junction without moving files");
        using (var session = fixture.History.Open())
        {
            Throws<IOException>(() => { using var concurrent = fixture.History.Open(); }, "Concurrent history session rejected");
        }

        fixture = Moved("physical-mismatch.pdf");
        using (var session = fixture.History.Open())
            session.Save(fixture.Entry with { Before = fixture.Entry.Before with
                { Identity = fixture.Entry.Before.Identity! with { PhysicalPath = fixture.Entry.Before.Identity!.PhysicalPath + ".different" } } });
        Check(Undo(fixture.History, fixture.Entry.Id).FailedCount == 1 && files.FileExists(fixture.Entry.MovedPath)
            && !files.FileExists(fixture.Entry.OriginalPath), "Original physical destination mismatch fails before rename");

        fixture = Moved("undo-intent-save-fails.pdf");
        result = new FileUndoService(new FailingHistoryRepository(fixture.History, 1), files.CreateMoveStore()).Execute([fixture.Entry.Id], true);
        Check(result.FailedCount == 1 && files.FileExists(fixture.Entry.MovedPath)
            && !files.FileExists(fixture.Entry.OriginalPath), "Undo intent failure never performs rename");

        fixture = Moved("pending-at-target.pdf");
        using (var session = fixture.History.Open()) session.Save(fixture.Entry with { State = FileHistoryState.UndoPending });
        Check(Undo(fixture.History, fixture.Entry.Id).SkippedCount == 1, "Pending record is not directly executable");
        Recover(fixture.History);
        Check(Reload(fixture.History).State == FileHistoryState.Moved && files.FileExists(fixture.Entry.MovedPath), "Recovery verifies unchanged target; no automatic move");

        fixture = Moved("pending-at-original.pdf");
        using (var session = fixture.History.Open()) session.Save(fixture.Entry with { State = FileHistoryState.UndoPending });
        using (var operation = files.CreateMoveStore().OpenVerifiedMove(fixture.Entry.MovedPath, fixture.Entry.OriginalPath,
            Path.GetDirectoryName(fixture.Entry.MovedPath)!, fixture.Entry.After!, CancellationToken.None))
        {
            operation.RequireDestinationPhysicalPath(fixture.Entry.Before.Identity!.PhysicalPath);
            operation.Commit(CancellationToken.None); // Crash simulated by intentionally omitting final journal save.
        }
        Recover(fixture.History);
        Check(Reload(fixture.History).State == FileHistoryState.Undone && files.FileExists(fixture.Entry.OriginalPath), "Recovery completes bookkeeping only for verified original object");

        fixture = Moved("ambiguous.pdf");
        files.WriteAllText(fixture.Entry.OriginalPath, "another file");
        using (var session = fixture.History.Open()) session.Save(fixture.Entry with { State = FileHistoryState.UndoPending });
        Recover(fixture.History);
        Check(Reload(fixture.History).State == FileHistoryState.NeedsReview && Undo(fixture.History, fixture.Entry.Id).SkippedCount == 1, "Ambiguous recovery disables Undo");

        fixture = Moved("pending-forward.pdf");
        using (var session = fixture.History.Open()) session.Save(fixture.Entry with { State = FileHistoryState.MovePending, After = null });
        Recover(fixture.History);
        Check(Reload(fixture.History).State == FileHistoryState.NeedsReview, "Uncompleted forward record cannot become an Undo candidate");

        var first = MoveFixture(root, "partial-one.pdf");
        var second = MoveFixture(root, "partial-two.pdf");
        var shared = files.HistoryRepository(files.HistoryPath("partial-undo.json"));
        CreateMoveService(history: shared).Execute(Approved(first.SourceFolder, first.Item));
        CreateMoveService(history: shared).Execute(Approved(second.SourceFolder, second.Item));
        files.WriteAllText(first.Item.SourcePath, "occupied");
        Guid[] ids;
        using (var session = shared.Open()) ids = session.Entries.Select(e => e.Id).ToArray();
        result = Undo(shared, ids);
        Check(result.SkippedCount == 1 && result.UndoneCount == 1, "Partial Undo failure does not block another safe file");

        string badPath = files.HistoryPath("corrupt-history.json");
        files.WriteAllText(badPath, "{broken");
        var corrupt = files.HistoryRepository(badPath);
        Throws<JsonException>(() => { using var session = corrupt.Open(); }, "Corrupt JSON rejected");
        var move = MoveFixture(root, "no-history-write.pdf");
        Check(CreateMoveService(history: corrupt).Execute(Approved(move.SourceFolder, move.Item)).FailedCount == 1
            && files.FileExists(move.Item.SourcePath) && files.ReadAllText(badPath) == "{broken", "Corrupt history preserved; move refused");
        Check(new FileUndoService(corrupt, files.CreateMoveStore()).Execute([Guid.NewGuid()], true).FailedCount == 1
            && files.ReadAllText(badPath) == "{broken", "Corrupt history blocks Undo without reset");
        Check(CreateMoveService(history: forbiddenHistory).Execute(Approved(move.SourceFolder, move.Item)).FailedCount == 1, "Unreadable history blocks forward move");

        var noIntent = new FailingHistoryRepository(files.HistoryRepository(files.HistoryPath("intent-failure.json")), 1);
        Check(CreateMoveService(history: noIntent).Execute(Approved(move.SourceFolder, move.Item)).FailedCount == 1
            && files.FileExists(move.Item.SourcePath) && !files.DirectoryExists(move.TargetFolder), "Intent write failure occurs before destination creation/rename");
        var afterFailureRepo = files.HistoryRepository(files.HistoryPath("completion-failure.json"));
        var afterFailure = new FailingHistoryRepository(afterFailureRepo, 2);
        Check(CreateMoveService(history: afterFailure).Execute(Approved(move.SourceFolder, move.Item)).MovedCount == 1
            && files.FileExists(move.Item.DestinationPath), "Completion journal failure never hides an actual move");
        Recover(afterFailureRepo);
        Check(Reload(afterFailureRepo).State == FileHistoryState.NeedsReview, "Forward completion failure disables Undo");

        fixture = Moved("undo-save-fails.pdf");
        result = new FileUndoService(new FailingHistoryRepository(fixture.History, 2), files.CreateMoveStore()).Execute([fixture.Entry.Id], true);
        Check(result.UndoneCount == 1 && files.FileExists(fixture.Entry.OriginalPath), "Actual Undo remains visible if completion save fails");
        Recover(fixture.History);
        Check(Reload(fixture.History).State == FileHistoryState.Undone, "Interrupted Undo final save recovered from real object");

        string external = files.HistoryPath("external-change-history.json");
        var externalHistory = files.HistoryRepository(external);
        using (var session = externalHistory.Open())
        {
            files.WriteAllText(external, "changed externally");
            Throws<IOException>(() => session.Save(fixture.Entry), "External journal edits detected before overwrite");
        }
        Check(files.ReadAllText(external) == "changed externally", "External changed contents preserved");
        using (var session = fixture.History.Open())
        {
            Throws<JsonException>(() => session.Save(fixture.Entry with { After = fixture.Entry.After! with { Sha256 = new string('0', 64) } }), "Inconsistent before/after content rejected before I/O");
        }
    }

    private sealed class UnavailableHistoryRepository : IFileHistoryRepository
    {
        public int Opens { get; private set; }
        public IFileHistorySession Open() { Opens++; throw new UnauthorizedAccessException("Simulated inaccessible history"); }
    }

    private sealed class FailingHistoryRepository(IFileHistoryRepository inner, int failSave) : IFileHistoryRepository
    {
        public IFileHistorySession Open() => new FailingSession(inner.Open(), failSave);
        private sealed class FailingSession(IFileHistorySession inner, int failSave) : IFileHistorySession
        {
            private int saves;
            public IReadOnlyList<FileHistoryEntry> Entries => inner.Entries;
            public void Save(FileHistoryEntry entry)
            {
                if (++saves == failSave) throw new IOException("Simulated history write failure");
                inner.Save(entry);
            }
            public void Dispose() => inner.Dispose();
        }
    }

    private sealed class MissingUndoFolderStore(IFileMoveStore inner, string missing) : IFileMoveStore
    {
        public FileAttributes? GetAttributes(string path) => path.Equals(missing, StringComparison.OrdinalIgnoreCase) ? null : inner.GetAttributes(path);
        public bool IsLocalFixedDrive(string root) => inner.IsLocalFixedDrive(root);
        public IVerifiedFileMove OpenVerifiedMove(string source, string destination, string sourceFolder, FileSnapshot expected, CancellationToken token)
            => inner.OpenVerifiedMove(source, destination, sourceFolder, expected, token);
    }
}
