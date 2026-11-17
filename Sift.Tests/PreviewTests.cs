using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static void TestPreview(string root)
    {
        var source = files.CreateDirectory(Path.Combine(root, "preview-source")).FullName;
        var target = Path.Combine(root, "preview-target");
        var hiddenPath = Path.Combine(source, "lecture-hidden.pdf");
        var service = new PreviewService(new FileListingService(path => files.ReadAttributes(path)
            | (string.Equals(path, hiddenPath, StringComparison.OrdinalIgnoreCase) ? FileAttributes.Hidden : 0)));
        var listing = new FileListingService();
        var first = new OrganizationRule
        {
            Name = "Dersler", TargetFolder = target, Keywords = ["lecture", "ders"], Extensions = [".pdf", ".pptx"],
            SizeInBytes = 2, SizeComparison = SizeComparison.GreaterThan,
            ModifiedDate = DateTime.Today.AddDays(1), DateComparison = DateComparison.Before
        };
        var second = new OrganizationRule { Name = "PDF", TargetFolder = Path.Combine(root, "second-target"), Extensions = ["pdf"] };
        var file = Path.Combine(source, "CENG-lecture-1.PDF");
        files.WriteAllText(file, "test content");
        var originalContent = files.ReadAllBytes(file);
        var originalTime = files.GetLastWriteTime(file);
        var result = service.Create(source, new(), [first]);
        Check(result.Items.Single().Status == PreviewStatus.Planned, "Preview single match");
        Check(result.Items.Single().RuleId == first.Id && result.Items.Single().DestinationPath == Path.Combine(target, "CENG-lecture-1.PDF"), "Preview retains full paths and chosen rule identity");
        Check(!files.DirectoryExists(target), "Preview never creates target folder");
        Check(result.MatchedCount == 1 && result.TotalCount == 1 && result.ConflictCount == 0 && result.UnmatchedCount == 0, "Preview counters");
        result = service.Create(source, new(), [first, second]);
        Check(result.Items.Single().RuleId == first.Id, "First active matching rule wins");
        result = service.Create(source, new(), [second, first]);
        Check(result.Items.Single().RuleId == second.Id, "Priority reversal changes selected rule");
        second.IsActive = false;
        Check(service.Create(source, new(), [second, first]).Items.Single().RuleId == first.Id, "Inactive higher rule ignored");
        first.IsActive = false;
        result = service.Create(source, new(), [first, second]);
        Check(result.TotalCount == 0 && result.Notice.Contains("Aktif kural yok"), "No active rules notice");
        first.IsActive = true;
        files.WriteAllText(Path.Combine(source, "notes.txt"), "notes");
        files.WriteAllText(Path.Combine(source, "ders.pptx"), "lecture notes");
        files.WriteAllText(Path.Combine(source, "lecture-empty.pdf"), "");
        result = service.Create(source, new(), [first]);
        Check(result.Items.Single(i => i.FileName == "ders.pptx").Status == PreviewStatus.Planned, "Preview OR keyword and extension");
        Check(result.Items.Single(i => i.FileName == "notes.txt").Status == PreviewStatus.NoMatch, "Preview unmatched file");
        Check(result.Items.Single(i => i.FileName == "lecture-empty.pdf").Status == PreviewStatus.NoMatch, "Preview size condition enforced");
        first.ModifiedDate = DateTime.Today.AddDays(-1);
        Check(service.Create(source, new(), [first]).MatchedCount == 0, "Preview date condition enforced");
        first.ModifiedDate = DateTime.Today.AddDays(1);

        files.CreateDirectory(target);
        var existing = Path.Combine(target, Path.GetFileName(file));
        files.WriteAllText(existing, "do not overwrite");
        result = service.Create(source, new(), [first]);
        Check(result.Items.Single(i => i.SourcePath == file).Status == PreviewStatus.Conflict, "Existing target collision");
        Check(files.ReadAllText(existing) == "do not overwrite", "Existing target bytes preserved");

        var duplicateRoot = files.CreateDirectory(Path.Combine(root, "duplicates")).FullName;
        foreach (string child in new[] { "one", "two" })
        {
            var folder = files.CreateDirectory(Path.Combine(duplicateRoot, child)).FullName;
            files.WriteAllText(Path.Combine(folder, child == "one" ? "lecture.pdf" : "LECTURE.PDF"), child);
        }
        var duplicateRule = new OrganizationRule { Name = "Duplicates", TargetFolder = Path.Combine(root, "duplicate-target"), Extensions = ["pdf"] };
        result = service.Create(duplicateRoot, new(false, true), [duplicateRule]);
        Check(result.ConflictCount == 2 && result.Items.All(i => i.Status == PreviewStatus.Conflict), "All sources sharing target marked conflict, case insensitive");
        Check(!files.DirectoryExists(duplicateRule.TargetFolder), "Collisions create no target folder");
        Check(service.Create(duplicateRoot, new(), [duplicateRule]).TotalCount == 0, "Preview respects recursion off");

        var sameFolderRule = RuleValues.Normalize(first);
        sameFolderRule.TargetFolder = source;
        result = service.Create(source, new(), [sameFolderRule]);
        Check(result.Items.Single(i => i.SourcePath == file).Status == PreviewStatus.Skipped, "Identical source and destination skipped");
        Check(result.Items.Single(i => i.SourcePath == file).Detail.Contains("aynı"), "Same path explained");
        var missingTarget = RuleValues.Normalize(first);
        missingTarget.Id = Guid.NewGuid();
        missingTarget.TargetFolder = "";
        var snapshots = listing.Scan(source, new()).Files;
        result = service.Build(snapshots, source, [missingTarget, first]);
        Check(result.Items.Single(i => i.SourcePath == file).Status == PreviewStatus.Skipped
            && result.Items.Single(i => i.SourcePath == file).RuleId == missingTarget.Id, "Missing target shown, no fallback to lower rule");
        foreach (var invalidPath in new[] { "relative", @"C:\bad|folder", @"C:\CON", @"C:\bad.\child", @"\\?\C:\target" })
        {
            missingTarget.TargetFolder = invalidPath;
            Check(service.Build(snapshots, source, [missingTarget]).Items.Single(i => i.SourcePath == file).Status == PreviewStatus.Skipped, "Invalid target safely skipped: " + invalidPath);
        }
        missingTarget.TargetFolder = existing; // Klasör yolu yerine mevcut dosya.
        Check(service.Build(snapshots, source, [missingTarget]).Items.Single(i => i.SourcePath == file).Status == PreviewStatus.Skipped, "File used as target folder rejected");

        var nestedTarget = files.CreateDirectory(Path.Combine(source, "organized")).FullName;
        files.WriteAllText(Path.Combine(nestedTarget, "lecture-organized.pdf"), "already organized");
        var nestedRule = RuleValues.Normalize(first);
        nestedRule.TargetFolder = nestedTarget;
        result = service.Create(source, new(false, true), [nestedRule]);
        Check(result.Items.Single(i => i.FileName == "lecture-organized.pdf").Status == PreviewStatus.Skipped, "Files inside target subtree not reorganized");
        Check(result.Items.Single(i => i.SourcePath == file).Status == PreviewStatus.Planned, "Source file still eligible with nested target");
        var hidden = Path.Combine(source, "lecture-hidden.pdf");
        files.WriteAllText(hidden, "hidden");
        // Hidden koşulu kontrollü metadata ile sağlanır; dosya özniteliği değiştirilmez.
        Check(!service.Create(source, new(), [first]).Items.Any(i => i.SourcePath == hidden), "Preview respects hidden off");
        Check(service.Create(source, new(true), [first]).Items.Any(i => i.SourcePath == hidden), "Preview respects hidden on");
        var changing = Path.Combine(source, "lecture-changing.pdf");
        files.WriteAllText(changing, "before");
        snapshots = listing.Scan(source, new()).Files;
        files.WriteAllText(changing, "changed with different length");
        result = service.Build(snapshots, source, [first]);
        Check(result.Items.Single(i => i.SourcePath == changing).Status == PreviewStatus.Skipped, "Changed file safely skipped");
        files.DeleteFile(changing); // Yalnızca bu testin oluşturduğu geçici fixture.
        Check(service.Build(snapshots, source, [first]).Items.Single(i => i.SourcePath == changing).Status == PreviewStatus.Skipped, "Disappearing file safely skipped");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Throws<OperationCanceledException>(() => service.Create(source, new(), [first], cancellation.Token), "Preview cancellation");
        Throws<DirectoryNotFoundException>(() => service.Create(Path.Combine(root, "missing-preview-root"), new(), [first]), "Missing preview source reported");
        Check(files.ReadAllBytes(file).SequenceEqual(originalContent) && files.GetLastWriteTime(file) == originalTime, "Preview leaves source contents and modification time unchanged");
        var sourceSnapshot = listing.Scan(source, new()).Files.Single(i => i.FullPath == file);
        var wrongName = new FileItem
        {
            FullPath = sourceSnapshot.FullPath, Name = "../outside.pdf", Extension = ".pdf",
            SizeInBytes = sourceSnapshot.SizeInBytes, LastModified = sourceSnapshot.LastModified
        };
        Check(service.Build([wrongName], source, [first]).Items.Single().Status == PreviewStatus.Skipped, "Inconsistent model cannot escape destination folder");
        Throws<OperationCanceledException>(() => service.Create(source, new(), [], cancellation.Token), "Cancelled preview with no rules");
    }
}
