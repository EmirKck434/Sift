using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static FileMoveService CreateMoveService(IFileMoveStore? store = null, Sift.Data.IFileHistoryRepository? history = null)
        => new FileMoveService(store ?? files.CreateMoveStore(), history ?? files.HistoryRepository());

    private static (string SourceFolder, string TargetFolder, PreviewItem Item) MoveFixture(string root, string name = "file.pdf")
    {
        string fixture = files.CreateDirectory(Path.Combine(root, "move-" + Guid.NewGuid().ToString("N"))).FullName;
        string source = files.CreateDirectory(Path.Combine(fixture, "source")).FullName;
        string target = Path.Combine(fixture, "target", "documents");
        files.WriteAllText(Path.Combine(source, name), "original contents: " + name);
        var rule = Rule(target);
        var item = new PreviewService().Create(source, new(), [rule]).Items.Single();
        Check(item.Status == PreviewStatus.Planned && item.SourceSnapshot is not null, "Move fixture contains verified preview row");
        return (source, target, item);
    }

    private static FileMoveRequest Approved(string source, params PreviewItem[] items)
        => new(source, items, IsPreviewCurrent: true, IsConfirmed: true);

    private static void TestFileMoves(string root)
    {
        TestMoveSafetyRegressions(root);
        TestNativeRenameFailureResults(root);
        TestAbsoluteMoveRegressions(root);
        var service = CreateMoveService(files.CreateMoveStore());
        var fixture = MoveFixture(root);
        var original = files.ReadAllText(fixture.Item.SourcePath);
        var result = service.Execute(Approved(fixture.SourceFolder, fixture.Item));
        Check(result.MovedCount == 1 && result.FailedCount == 0, "Successful same-volume move");
        Check(!files.FileExists(fixture.Item.SourcePath) && files.ReadAllText(fixture.Item.DestinationPath) == original, "Move preserves contents and removes only approved source entry");

        fixture = MoveFixture(root);
        files.CreateDirectory(fixture.TargetFolder);
        files.WriteAllText(fixture.Item.DestinationPath, "existing target");
        result = service.Execute(Approved(fixture.SourceFolder, fixture.Item));
        Check(result.SkippedCount == 1 && files.FileExists(fixture.Item.SourcePath), "Existing target skips source");
        Check(files.ReadAllText(fixture.Item.DestinationPath) == "existing target", "Existing target never overwritten");

        fixture = MoveFixture(root);
        files.DeleteFile(fixture.Item.SourcePath);
        Check(service.Execute(Approved(fixture.SourceFolder, fixture.Item)).SkippedCount == 1, "Missing source skipped");
        Check(!files.DirectoryExists(fixture.TargetFolder), "Missing source creates no target folder");

        fixture = MoveFixture(root);
        files.WriteAllText(fixture.Item.SourcePath, "changed since preview");
        Check(service.Execute(Approved(fixture.SourceFolder, fixture.Item)).SkippedCount == 1, "Changed source skipped");
        Check(files.ReadAllText(fixture.Item.SourcePath) == "changed since preview", "Changed source preserved");
        Check(!files.DirectoryExists(fixture.TargetFolder), "Changed source creates no target folder");

        fixture = MoveFixture(root);
        var wrongHash = fixture.Item with { SourceSnapshot = fixture.Item.SourceSnapshot! with { Sha256 = new string('0', 64) } };
        Check(service.Execute(Approved(fixture.SourceFolder, wrongHash)).SkippedCount == 1, "Hash mismatch rejected even when timestamps and length agree");
        var samePath = fixture.Item with { TargetFolder = fixture.SourceFolder, DestinationPath = fixture.Item.SourcePath };
        Check(service.Execute(Approved(fixture.SourceFolder, samePath)).SkippedCount == 1, "Same source and destination skipped");

        var probe = new MoveStoreProbe(files.CreateMoveStore());
        var probedService = CreateMoveService(probe);
        Check(probedService.Execute(new FileMoveRequest(fixture.SourceFolder, [fixture.Item], true, false)).SkippedCount == 1, "User cancellation skips all rows");
        Check(probedService.Execute(new FileMoveRequest(fixture.SourceFolder, [fixture.Item], false, true)).SkippedCount == 1, "Stale preview cannot move");
        Check(probe.Calls == 0, "No approval or stale preview causes no move-store I/O");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Check(probedService.Execute(Approved(fixture.SourceFolder, fixture.Item), cancellation.Token).SkippedCount == 1 && probe.Calls == 0, "Cancelled batch performs no I/O");
        Check(!files.DirectoryExists(fixture.TargetFolder), "Cancellation creates no folders");

        var nonCandidates = new[] { PreviewStatus.Conflict, PreviewStatus.NoMatch, PreviewStatus.Skipped }
            .Select(status => fixture.Item with { Status = status }).ToArray();
        Check(probedService.Execute(Approved(fixture.SourceFolder, nonCandidates)).SkippedCount == 3 && probe.Calls == 0, "Only planned rows can reach file operations");
        Check(service.Execute(Approved(fixture.SourceFolder, fixture.Item, fixture.Item)).SkippedCount == 2, "Duplicate approved sources rejected");

        var invalid = fixture.Item with { TargetFolder = @"\\server\share", DestinationPath = @"\\server\share\file.pdf" };
        Check(service.Execute(Approved(fixture.SourceFolder, invalid)).SkippedCount == 1, "UNC target rejected");
        invalid = fixture.Item with { TargetFolder = "//server/share", DestinationPath = "//server/share/file.pdf" };
        Check(service.Execute(Approved(fixture.SourceFolder, invalid)).SkippedCount == 1, "Alternate UNC separators rejected");
        invalid = fixture.Item with { DestinationPath = Path.Combine(root, "unexpected.pdf") };
        Check(service.Execute(Approved(fixture.SourceFolder, invalid)).SkippedCount == 1, "Destination cannot differ from displayed target");
        invalid = fixture.Item with { SourceSnapshot = null };
        Check(service.Execute(Approved(fixture.SourceFolder, invalid)).SkippedCount == 1, "Unverified old preview row rejected");
        invalid = fixture.Item with { TargetFolder = Path.GetPathRoot(root)!, DestinationPath = Path.Combine(Path.GetPathRoot(root)!, fixture.Item.FileName) };
        Check(service.Execute(Approved(fixture.SourceFolder, invalid)).SkippedCount == 1, "Disk root target rejected");
        invalid = fixture.Item with { TargetFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SiftTest"),
            DestinationPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SiftTest", fixture.Item.FileName) };
        Check(service.Execute(Approved(fixture.SourceFolder, invalid)).SkippedCount == 1, "Protected Windows target rejected before target I/O");
        string otherDrive = char.ToUpperInvariant(Path.GetPathRoot(root)![0]) == 'Z' ? @"Y:\other" : @"Z:\other";
        invalid = fixture.Item with { TargetFolder = otherDrive, DestinationPath = Path.Combine(otherDrive, fixture.Item.FileName) };
        Check(service.Execute(Approved(fixture.SourceFolder, invalid)).SkippedCount == 1, "Cross-drive move refused before target probing");

        var linked = new MoveStoreProbe(files.CreateMoveStore())
        {
            AttributesOverride = path => string.Equals(path, fixture.Item.SourcePath, StringComparison.OrdinalIgnoreCase) ? FileAttributes.ReparsePoint : null
        };
        Check(CreateMoveService(linked).Execute(Approved(fixture.SourceFolder, fixture.Item)).SkippedCount == 1 && linked.Moves == 0, "Source symlink/reparse point refused");
        linked = new MoveStoreProbe(files.CreateMoveStore())
        {
            AttributesOverride = path => string.Equals(path, fixture.TargetFolder, StringComparison.OrdinalIgnoreCase)
                ? FileAttributes.Directory | FileAttributes.ReparsePoint : null
        };
        Check(CreateMoveService(linked).Execute(Approved(fixture.SourceFolder, fixture.Item)).SkippedCount == 1 && linked.Moves == 0, "Target junction/mount point refused");

        string directory = files.CreateDirectory(Path.Combine(fixture.SourceFolder, "folder.pdf")).FullName;
        invalid = fixture.Item with { SourcePath = directory, FileName = "folder.pdf", DestinationPath = Path.Combine(fixture.TargetFolder, "folder.pdf") };
        Check(service.Execute(Approved(fixture.SourceFolder, invalid)).SkippedCount == 1, "Directory cannot be moved as file");

        var partial = MoveFixture(root, "fail.pdf");
        files.WriteAllText(Path.Combine(partial.SourceFolder, "success.pdf"), "success");
        var partialPlan = new PreviewService().Create(partial.SourceFolder, new(), [Rule(partial.TargetFolder)]).Items.ToArray();
        var failing = new MoveStoreProbe(files.CreateMoveStore())
        {
            BeforeMove = (source, _) => { if (Path.GetFileName(source) == "fail.pdf") throw new IOException("Simulated file lock."); }
        };
        result = CreateMoveService(failing).Execute(Approved(partial.SourceFolder, partialPlan));
        Check(result.FailedCount == 1 && result.MovedCount == 1, "One failure does not stop other files");
        Check(files.FileExists(Path.Combine(partial.SourceFolder, "fail.pdf")), "Failed source preserved");
        Check(files.ReadAllText(Path.Combine(partial.TargetFolder, "success.pdf")) == "success", "Other source moved safely");

        var race = MoveFixture(root);
        var racing = new MoveStoreProbe(files.CreateMoveStore())
        {
            BeforeMove = (_, destination) => files.WriteAllText(destination, "appeared after check")
        };
        result = CreateMoveService(racing).Execute(Approved(race.SourceFolder, race.Item));
        Check(result.FailedCount == 1 && files.FileExists(race.Item.SourcePath), "Target race preserves source");
        Check(files.ReadAllText(race.Item.DestinationPath) == "appeared after check", "No-overwrite holds if target appears after final check");
    }

    private static void TestMoveSafetyRegressions(string root)
    {
        var fixture = MoveFixture(root);
        var service = CreateMoveService(files.CreateMoveStore());
        var identity = fixture.Item.SourceSnapshot!.Identity!;
        var missingIdentity = fixture.Item with { SourceSnapshot = fixture.Item.SourceSnapshot! with { Identity = null } };
        Check(service.Execute(Approved(fixture.SourceFolder, missingIdentity)).SkippedCount == 1, "Missing physical identity refuses move");
        foreach (var changedIdentity in new[] { identity with { FileId = identity.FileId + 1 },
            identity with { VolumeSerial = identity.VolumeSerial ^ 1u },
            identity with { PhysicalPath = identity.PhysicalPath + ".different" }, identity with { LinkCount = 2 } })
        {
            var changed = fixture.Item with { SourceSnapshot = fixture.Item.SourceSnapshot! with { Identity = changedIdentity } };
            Check(service.Execute(Approved(fixture.SourceFolder, changed)).SkippedCount == 1, "Physical identity/path/link mismatch refuses move");
        }
        var aliasProbe = new MoveStoreProbe(files.CreateMoveStore());
        string alias = Path.Combine(fixture.SourceFolder, "PROGRA~1");
        var aliased = fixture.Item with { TargetFolder = alias, DestinationPath = Path.Combine(alias, fixture.Item.FileName) };
        Check(CreateMoveService(aliasProbe).Execute(Approved(fixture.SourceFolder, aliased)).SkippedCount == 1
            && aliasProbe.Calls == 0, "8.3/tilde alias rejected before disk access");
        Check(files.FileExists(fixture.Item.SourcePath) && !files.DirectoryExists(fixture.TargetFolder), "Identity rejection creates no folders");
        var unavailable = new MoveStoreProbe(files.CreateMoveStore())
        {
            BeforeOpen = () => throw new NotSupportedException("Simulated physical path API failure.")
        };
        Check(CreateMoveService(unavailable).Execute(Approved(fixture.SourceFolder, fixture.Item)).SkippedCount == 1
            && unavailable.Moves == 0 && files.FileExists(fixture.Item.SourcePath), "Physical validation failure has no unsafe move fallback");

        bool replacementBlocked = false;
        var locked = new MoveStoreProbe(files.CreateMoveStore())
        {
            BeforeMove = (source, _) =>
            {
                try { files.WriteAllText(source, "replacement"); }
                catch (IOException) { replacementBlocked = true; }
            }
        };
        var result = CreateMoveService(locked).Execute(Approved(fixture.SourceFolder, fixture.Item));
        Check(replacementBlocked && result.MovedCount == 1, "Source replacement blocked while validated handle is retained");
        Check(files.ReadAllText(fixture.Item.DestinationPath).StartsWith("original contents:"), "Verified source object is moved");

        fixture = MoveFixture(root);
        using var beforeCommit = new CancellationTokenSource();
        var stopping = new MoveStoreProbe(files.CreateMoveStore()) { BeforeMove = (_, _) => beforeCommit.Cancel() };
        result = CreateMoveService(stopping).Execute(Approved(fixture.SourceFolder, fixture.Item), beforeCommit.Token);
        Check(result.WasCancelled && result.MovedCount == 0 && result.SkippedCount == 1
            && files.FileExists(fixture.Item.SourcePath), "Cancellation at commit boundary prevents rename");

        fixture = MoveFixture(root, "one.pdf");
        files.WriteAllText(Path.Combine(fixture.SourceFolder, "two.pdf"), "two");
        var plan = new PreviewService().Create(fixture.SourceFolder, new(), [Rule(fixture.TargetFolder)]).Items.ToArray();
        using var afterCommit = new CancellationTokenSource();
        var lateStop = new MoveStoreProbe(files.CreateMoveStore()) { AfterMove = (_, _) => afterCommit.Cancel() };
        result = CreateMoveService(lateStop).Execute(Approved(fixture.SourceFolder, plan), afterCommit.Token);
        Check(result.WasCancelled && result.MovedCount == 1 && result.SkippedCount == 1, "Cancellation after successful rename retains actual success and stops remaining rows");
        Check(files.FileExists(result.Items.Single(i => i.Status == FileMoveStatus.Moved).Plan.DestinationPath), "Late cancellation does not claim completed move was skipped");
    }

    private static void TestAbsoluteMoveRegressions(string root)
    {
        var service = CreateMoveService(files.CreateMoveStore());
        var existing = MoveFixture(root, "ders-öğrenci.pdf");
        files.CreateDirectory(existing.TargetFolder);
        var result = service.Execute(Approved(existing.SourceFolder, existing.Item));
        Check(result.MovedCount == 1 && result.FailedCount == 0,
            "Production absolute rename works with a pre-existing empty target and Unicode name");
        Check(!files.FileExists(existing.Item.SourcePath)
            && files.ReadAllText(existing.Item.DestinationPath) == "original contents: ders-öğrenci.pdf",
            "Unicode destination preserves the verified contents");

        var nested = MoveFixture(root, "ders-öğrenci.pdf");
        string parent = Path.GetDirectoryName(nested.TargetFolder)!;
        int folderLength = 235 - nested.Item.FileName.Length - 1;
        int segmentLength = folderLength - parent.Length - 1;
        Check(segmentLength is > 0 and <= 255, "Long-path regression remains within a valid workspace component");
        string target = Path.Combine(parent, new string('d', segmentLength));
        var item = new PreviewService().Create(nested.SourceFolder, new(), [Rule(target)]).Items.Single();
        long physicalDestinationLength = item.DestinationPath.Length
            + item.SourceSnapshot!.Identity!.PhysicalPath.Length - item.SourcePath.Length;
        Check(item.DestinationPath.Length <= 240 && physicalDestinationLength >= 260,
            "DOS path respects policy while physical GUID name exceeds old fixed buffer");
        result = service.Execute(Approved(nested.SourceFolder, item));
        Check(result.MovedCount == 1 && result.FailedCount == 0 && !files.FileExists(item.SourcePath),
            "Variable UTF-16 buffer supports the verified physical GUID destination");
        Check(files.ReadAllText(item.DestinationPath) == "original contents: ders-öğrenci.pdf",
            "Long physical destination preserves original Unicode fixture contents");
    }

    private static void TestNativeRenameFailureResults(string root)
    {
        foreach (int code in new[] { 32, 87 })
        {
            var fixture = MoveFixture(root);
            string original = files.ReadAllText(fixture.Item.SourcePath);
            var probe = new MoveStoreProbe(files.CreateMoveStore())
            {
                BeforeMove = (_, _) => throw new IOException($"Simulated native rename failure: {code}.",
                    new System.ComponentModel.Win32Exception(code))
            };
            var result = CreateMoveService(probe).Execute(Approved(fixture.SourceFolder, fixture.Item));
            Check(result.FailedCount == 1 && result.MovedCount == 0 && probe.Moves == 0,
                $"Native error {code} cannot become success or use a fallback");
            Check(files.ReadAllText(fixture.Item.SourcePath) == original && !files.FileExists(fixture.Item.DestinationPath),
                $"Native error {code} preserves source contents and does not create a destination file");
            Check(result.Items.Single().Detail.Contains(code.ToString(), StringComparison.Ordinal),
                $"Native error {code} remains visible in per-file explanation");
        }
    }

    private sealed class MoveStoreProbe(IFileMoveStore inner) : IFileMoveStore
    {
        public int Calls { get; private set; }
        public int Moves { get; private set; }
        public Func<string, FileAttributes?>? AttributesOverride { get; init; }
        public Action<string, string>? BeforeMove { get; init; }
        public FileAttributes? GetAttributes(string path) { Calls++; return AttributesOverride?.Invoke(path) ?? inner.GetAttributes(path); }
        public bool IsLocalFixedDrive(string root) { Calls++; return inner.IsLocalFixedDrive(root); }
        public Action<string, string>? AfterMove { get; init; }
        public Action? BeforeOpen { get; init; }
        public IVerifiedFileMove OpenVerifiedMove(string source, string destination, string sourceFolder, FileSnapshot expected, CancellationToken token)
        {
            Calls++;
            BeforeOpen?.Invoke();
            return new ProbedMove(this, inner.OpenVerifiedMove(source, destination, sourceFolder, expected, token), source, destination);
        }
        private sealed class ProbedMove(MoveStoreProbe owner, IVerifiedFileMove inner, string source, string destination) : IVerifiedFileMove
        {
            public bool IsCommitted => inner.IsCommitted;
            public FileSnapshot CaptureCommittedSnapshot() => inner.CaptureCommittedSnapshot();
            public void RequireDestinationPhysicalPath(string expectedPath) => inner.RequireDestinationPhysicalPath(expectedPath);
            public void EnsureDestinationFolder(CancellationToken token) { owner.Calls++; inner.EnsureDestinationFolder(token); }
            public void Commit(CancellationToken token, Action? beforeRename = null)
            {
                owner.Calls++;
                owner.BeforeMove?.Invoke(source, destination);
                inner.Commit(token, beforeRename);
                owner.Moves++;
                owner.AfterMove?.Invoke(source, destination);
            }
            public void Dispose() => inner.Dispose();
        }
    }
}
