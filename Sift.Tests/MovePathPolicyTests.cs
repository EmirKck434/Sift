using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

// Pure metadata fixtures. No native calls, file writes, moves or real drive probing.
internal static class MovePathPolicyTests
{
    public static void Run(Action<bool, string> check)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Temp", "Sift6B2C-Logic-" + Guid.NewGuid().ToString("N"));
        string source = Path.Combine(root, "source");
        string target = Path.Combine(root, "target", "missing", "child");
        const string volume = @"\\?\Volume{11111111-1111-1111-1111-111111111111}";
        const string otherVolume = @"\\?\Volume{22222222-2222-2222-2222-222222222222}";
        var snapshot = new FileSnapshot(3, DateTime.UnixEpoch, DateTime.UnixEpoch, "ABC", FileAttributes.Normal,
            new FileIdentity(volume + @"\source\file.pdf", 1, 1, 1));
        var item = new PreviewItem
        {
            FileName = "file.pdf", SourcePath = Path.Combine(source, "file.pdf"),
            TargetFolder = target, DestinationPath = Path.Combine(target, "file.pdf"),
            RuleId = Guid.NewGuid(), SourceSnapshot = snapshot, Status = PreviewStatus.Planned
        };
        var metadata = new Dictionary<string, FileAttributes?>(StringComparer.OrdinalIgnoreCase)
        {
            [item.SourcePath] = FileAttributes.Normal,
            [item.DestinationPath] = null, [target] = null,
            [Path.GetDirectoryName(target)!] = null
        };
        int reads = 0;
        FileAttributes? Read(string path) { reads++; return metadata.TryGetValue(path, out var value) ? value : FileAttributes.Directory; }
        var policy = new MovePathPolicy(Read, _ => true);
        void Reject(Action action, string label)
        {
            try { action(); }
            catch (Exception ex) when (ex is NotSupportedException or ArgumentException or IOException or UnauthorizedAccessException)
            { check(true, label); return; }
            check(false, label);
        }
        var paths = policy.ValidatePaths(source, item);
        policy.VerifySourceAttributes(paths.Source);
        policy.EnsureDestinationAbsent(paths.Destination);
        check(paths.Destination == item.DestinationPath && reads > 0, "Safe metadata and missing target pass the shared policy without creating a folder");
        MovePathPolicy.ValidatePhysicalIdentity(snapshot, volume + @"\source", volume + @"\source", volume + @"\target\file.pdf", false);
        check(true, "Same verified physical volume is accepted");
        Reject(() => MovePathPolicy.ValidatePhysicalIdentity(snapshot, volume + @"\source", volume + @"\source",
            otherVolume + @"\target\file.pdf", false), "Different physical GUID volumes are rejected even with otherwise valid paths");
        Reject(() => MovePathPolicy.ValidatePhysicalIdentity(snapshot, volume + @"\source", volume + @"\source",
            volume + @"\file.pdf", true), "Physical volume-root destination is rejected");
        Reject(() => MovePathPolicy.ValidatePhysicalIdentity(snapshot with { Identity = snapshot.Identity! with { LinkCount = 2 } },
            volume + @"\source", volume + @"\source", volume + @"\target\file.pdf", false), "Hard links are rejected");
        Reject(() => MovePathPolicy.ValidatePhysicalIdentity(snapshot with { Identity = snapshot.Identity! with { FileId = 0 } },
            volume + @"\source", volume + @"\source", volume + @"\target\file.pdf", false), "Unverifiable file identity is rejected");
        Reject(() => MovePathPolicy.ValidatePhysicalIdentity(snapshot, volume + @"\other", volume + @"\source",
            volume + @"\target\file.pdf", false), "Physical source outside the selected tree is rejected");

        string drive = Path.GetPathRoot(root)!;
        string otherDrive = drive.StartsWith("Z:", StringComparison.OrdinalIgnoreCase) ? @"Y:\target" : @"Z:\target";
        Reject(() => policy.ValidatePaths(source, item with { TargetFolder = otherDrive,
            DestinationPath = Path.Combine(otherDrive, item.FileName) }), "Different drive letters are rejected");
        Reject(() => new MovePathPolicy(Read, _ => false).ValidatePaths(source, item), "Non-fixed or non-NTFS drive is rejected");
        foreach (var flag in new[] { FileAttributes.ReparsePoint, FileAttributes.ReadOnly, FileAttributes.System, FileAttributes.Directory })
        {
            metadata[item.SourcePath] = flag;
            Reject(() => policy.VerifySourceAttributes(item.SourcePath), "Unsafe source attributes rejected: " + flag);
        }
        metadata[item.SourcePath] = FileAttributes.Normal;
        metadata[target] = FileAttributes.Directory | FileAttributes.ReparsePoint;
        Reject(() => policy.ValidatePaths(source, item), "Symlink/junction destination is rejected");
        metadata[target] = null;
        metadata[Path.GetDirectoryName(target)!] = FileAttributes.Normal;
        Reject(() => policy.ValidatePaths(source, item), "A file blocking a missing destination's ancestor is rejected");
        metadata[Path.GetDirectoryName(target)!] = null;
        string protectedFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Reject(() => policy.ValidatePaths(source, item with { TargetFolder = protectedFolder,
            DestinationPath = Path.Combine(protectedFolder, item.FileName) }), "Protected destination is rejected");
        Reject(() => policy.ValidatePaths(source, item with { TargetFolder = "relative" }), "Invalid destination is rejected");
        Reject(() => policy.ValidatePaths(source, item with { SourcePath = Path.Combine(root, "outside.pdf") }), "Source traversal outside the selection is rejected");
        Reject(() => policy.ValidatePaths(source, item with { SourceSnapshot = null }), "Missing snapshot identity is rejected");
        Reject(() => policy.ValidatePaths(source, item with { TargetFolder = source, DestinationPath = item.SourcePath }), "Identical source and destination is rejected");
        Reject(() => new MovePathPolicy(_ => throw new UnauthorizedAccessException("Simulated access denial."), _ => true)
            .ValidatePaths(source, item), "Access denial is propagated instead of treating a folder as missing");

        metadata[item.DestinationPath] = FileAttributes.Normal;
        Reject(() => policy.EnsureDestinationAbsent(item.DestinationPath), "A destination collision is rejected");
        var store = new ChangedDestinationStore(Read);
        var result = new FileMoveService(store, new EmptyHistory(), new FileOperationCoordinator())
            .Execute(new(source, [item], true, true));
        check(result.MovedCount == 0 && result.SkippedCount == 1 && store.OpenCalls == 0,
            "Move rechecks a destination created after preview and never opens a move session");
    }

    private sealed class ChangedDestinationStore(Func<string, FileAttributes?> read) : IFileMoveStore
    {
        public int OpenCalls;
        public FileAttributes? GetAttributes(string path) => read(path);
        public bool IsLocalFixedDrive(string root) => true;
        public IVerifiedFileMove OpenVerifiedMove(string source, string destination, string sourceFolder,
            FileSnapshot expected, CancellationToken token)
        { OpenCalls++; throw new InvalidOperationException("A move must not be reached in this fixture."); }
    }
    private sealed class EmptyHistory : Sift.Data.IFileHistoryRepository, Sift.Data.IFileHistorySession
    {
        public IReadOnlyList<FileHistoryEntry> Entries => [];
        public Sift.Data.IFileHistorySession Open() => this;
        public void Save(FileHistoryEntry entry) => throw new InvalidOperationException("No journal write is expected.");
        public void Dispose() { }
    }
}
