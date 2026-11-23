using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// In-memory I/O doubles exercise production classification, not native rename or disk durability.
internal static class MoveResultReliabilityTests
{
    public static void Run(Action<bool, string> check)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Temp", "Sift6B2B-Logic-" + Guid.NewGuid().ToString("N"));
        var snapshot = new FileSnapshot(3, DateTime.UnixEpoch, DateTime.UnixEpoch, "ABC", FileAttributes.Normal,
            new FileIdentity(Path.Combine(root, "source", "file.pdf"), 1, 1, 1));
        PreviewItem Plan(string name) => new()
        {
            FileName = name, SourcePath = Path.Combine(root, "source", name), TargetFolder = Path.Combine(root, "target"),
            DestinationPath = Path.Combine(root, "target", name), RuleId = Guid.NewGuid(),
            SourceSnapshot = snapshot, Status = PreviewStatus.Planned
        };
        FileMoveResult Execute(string fault)
        {
            var plan = Plan("file.pdf");
            var store = new MemoryMoveStore(plan, snapshot, fault);
            var history = new MemoryHistory(fault);
            var service = new FileMoveService(store, history, new FileOperationCoordinator());
            var result = service.Execute(new(Path.Combine(root, "source"), [plan], true, true));
            check(store.Committed == (fault is not ("rename" or "intent")), fault + ": simulated commit state agrees with the scenario");
            return result;
        }

        var success = Execute("success");
        check(success.MovedCount == 1 && success.VerifiedCount == 1 && success.IncompleteCount == 0 && success.FailedCount == 0,
            "Fully verified and journaled move has correct counts");
        check(!MoveResultPresenter.Create(success).HasWarning && MoveResultPresenter.Create(success).Message.StartsWith("Move complete."),
            "Verified success has a normal summary");
        foreach (string fault in new[] { "snapshot", "mismatch", "history", "dispose" })
        {
            var result = Execute(fault);
            var row = result.Items.Single();
            var expected = fault == "history" ? FileMoveCompletion.HistoryIncomplete
                : fault == "dispose" ? FileMoveCompletion.Unknown : FileMoveCompletion.VerificationIncomplete;
            check(row.Completion == expected && result.MovedCount == 1 && result.FailedCount == 0
                && result.VerifiedCount == 0 && result.IncompleteCount == 1, fault + ": moved file is uncertain, not failed");
            var presentation = MoveResultPresenter.Create(result);
            check(presentation.HasWarning && presentation.Message.StartsWith("Warning:")
                && !presentation.Message.Contains("Move complete."), fault + ": unconditional success is never shown");
            check(presentation.AttentionItem == row && presentation.UndoNotice.Contains("not confirmed"),
                fault + ": uncertain row is prioritized and Undo is not guaranteed");
        }
        foreach (string fault in new[] { "rename", "intent" })
        {
            var result = Execute(fault);
            check(result.MovedCount == 0 && result.FailedCount == 1 && result.IncompleteCount == 0,
                fault + ": failure before commit never counts as moved");
            check(MoveResultPresenter.Create(result).HasWarning, fault + ": failed attempt has a warning summary");
        }

        var uncertain = new FileMoveItem(Plan("uncertain.pdf"), FileMoveStatus.Moved, "Inspect this file.",
            Completion: FileMoveCompletion.HistoryIncomplete);
        var failed = new FileMoveItem(Plan("failed.pdf"), FileMoveStatus.Failed, "Not moved.");
        var skipped = new FileMoveItem(Plan("skipped.pdf"), FileMoveStatus.Skipped, "Rejected.");
        var mixed = new FileMoveResult([success.Items[0], failed, skipped, uncertain]);
        var summary = MoveResultPresenter.Create(mixed);
        check(mixed.MovedCount == 2 && mixed.VerifiedCount == 1 && mixed.IncompleteCount == 1
            && mixed.FailedCount == 1 && mixed.SkippedCount == 1, "Mixed batch counts preserve actual moved totals");
        check(summary.AttentionItem == uncertain && summary.AttentionItem.Detail == "Inspect this file.",
            "Uncertain detail takes priority over both success and failure rows");
        check(summary.Counts.Contains("Completion uncertain: 1") && summary.Counts.Contains("Verified and finalized: 1"),
            "Summary exposes both completion counts");
        check(uncertain.StatusText.Contains("history incomplete") && uncertain.IsCompletionIncomplete,
            "History uncertainty is visible in the status column");
        var unknown = new FileMoveResult([new(Plan("unknown.pdf"), FileMoveStatus.Moved, "Legacy caller")]);
        check(unknown.IncompleteCount == 1 && MoveResultPresenter.Create(unknown).HasWarning,
            "Missing completion metadata fails closed for presentation");
        var rejected = new FileMoveResult([skipped]);
        check(MoveResultPresenter.Create(rejected).Message.StartsWith("No files were moved."),
            "Rejected files cannot produce a move-success summary");
        var stopped = MoveResultPresenter.Create(mixed with { WasCancelled = true });
        check(stopped.Message.StartsWith("Warning:") && stopped.Message.Contains("Stop was requested"),
            "Cancellation does not hide completion uncertainty");
        var blocked = new FileMoveResult([], StopReason: FileMoveStopReason.HistoryUnavailable);
        check(MoveResultPresenter.Create(blocked).HasWarning, "Batch-level history errors remain visible without an uncertain row");
    }

    private sealed class MemoryHistory(string fault) : IFileHistoryRepository, IFileHistorySession
    {
        private readonly List<FileHistoryEntry> entries = [];
        public IReadOnlyList<FileHistoryEntry> Entries => entries;
        public IFileHistorySession Open() => this;
        public void Save(FileHistoryEntry entry)
        {
            if (fault == "intent" || (fault == "history" && entry.State == FileHistoryState.Moved))
                throw new IOException("Simulated journal write failure.");
            entries.RemoveAll(e => e.Id == entry.Id);
            entries.Add(entry);
        }
        public void Dispose() { }
    }

    private sealed class MemoryMoveStore(PreviewItem plan, FileSnapshot snapshot, string fault) : IFileMoveStore
    {
        public bool Committed;
        public FileAttributes? GetAttributes(string path) => path == plan.SourcePath ? FileAttributes.Normal
            : path == plan.DestinationPath ? null : FileAttributes.Directory;
        public bool IsLocalFixedDrive(string root) => true;
        public IVerifiedFileMove OpenVerifiedMove(string source, string destination, string sourceFolder,
            FileSnapshot expected, CancellationToken cancellationToken) => new Operation(this, snapshot, fault);
        private sealed class Operation(MemoryMoveStore owner, FileSnapshot snapshot, string fault) : IVerifiedFileMove
        {
            public bool IsCommitted => owner.Committed;
            public void EnsureDestinationFolder(CancellationToken cancellationToken) { }
            public void RequireDestinationPhysicalPath(string expectedPath) { }
            public void Commit(CancellationToken token, Action? beforeRename = null)
            {
                if (fault == "rename") throw new IOException("Simulated rename failure.");
                owner.Committed = true;
            }
            public FileSnapshot CaptureCommittedSnapshot() => fault == "snapshot"
                ? throw new IOException("Simulated final SHA-256 read failure.")
                : fault == "mismatch" ? snapshot with { Sha256 = "CHANGED" } : snapshot;
            public void Dispose() { if (fault == "dispose") throw new IOException("Simulated cleanup failure."); }
        }
    }
}
