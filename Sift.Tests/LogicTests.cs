using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static void TestMatching(string root)
    {
        var matcher = new RuleMatchingService();
        var file = new FileItem { Name = "Banka_DEKONT.PDF", Extension = ".PDF", SizeInBytes = 2048, LastModified = new DateTime(2026, 5, 10, 14, 30, 0) };
        var rule = Rule(root);
        Check(matcher.Matches(file, rule), "PDF without dot, ignore case");
        rule.Extension = " .pDf ";
        Check(matcher.Matches(file, rule), "PDF with dot and whitespace");
        rule.NameContains = "dekont";
        Check(matcher.Matches(file, rule), "AND name and extension");
        rule.NameContains = "fatura";
        Check(!matcher.Matches(file, rule), "AND must reject one failed condition");
        rule.Extension = null;
        rule.NameContains = "banka";
        Check(matcher.Matches(file, rule), "Name-only match");
        rule.NameContains = null;
        rule.SizeInBytes = 2047;
        Check(matcher.Matches(file, rule), "Greater than");
        rule.SizeInBytes = 2048;
        Check(!matcher.Matches(file, rule), "Size equal is not greater");
        rule.SizeComparison = SizeComparison.LessThan;
        Check(!matcher.Matches(file, rule), "Size equal is not less");
        rule.SizeInBytes = 2049;
        Check(matcher.Matches(file, rule), "Less than");
        rule.ModifiedDate = new DateTime(2026, 5, 11);
        Check(matcher.Matches(file, rule), "Before day");
        rule.ModifiedDate = new DateTime(2026, 5, 10);
        Check(!matcher.Matches(file, rule), "Same day not before");
        rule.DateComparison = DateComparison.After;
        Check(!matcher.Matches(file, rule), "Same day not after");
        rule.ModifiedDate = new DateTime(2026, 5, 9);
        Check(matcher.Matches(file, rule), "After day");
        rule.Extension = "pdf";
        rule.NameContains = "dekont";
        Check(matcher.Matches(file, rule), "All four conditions");
        rule.IsActive = false;
        Check(!matcher.Matches(file, rule), "Inactive rule");
        rule.IsActive = true;
        rule.Extension = "txt";
        Check(!matcher.Matches(file, rule), "Wrong extension");
        rule = Rule(root);
        rule.Extension = null;
        Check(RuleValidation.GetError(rule) is not null, "Empty conditions invalid");
        rule.Extension = ".";
        Check(RuleValidation.GetError(rule) is not null, "Empty extension invalid");
        rule.Extension = "../pdf";
        Check(RuleValidation.GetError(rule) is not null, "Invalid extension");
        rule.Extension = "pdf";
        rule.SizeInBytes = -1;
        Check(RuleValidation.GetError(rule) is not null, "Negative size");
    }

    private static void TestJson(string root)
    {
        var path = Path.Combine(root, "data", "rules.json");
        var repo = files.RuleRepository(path);
        Check(repo.Load().Count == 0, "Missing JSON");
        var rule = Rule(root);
        var invalid = Rule(root);
        invalid.Name = "";
        Throws<ArgumentException>(() => repo.Save([invalid]), "Invalid new rule rejected");
        Check(!files.FileExists(path) && !files.DirectoryExists(Path.GetDirectoryName(path)!), "Invalid input creates no JSON, temp file or directory");
        Throws<ArgumentException>(() => repo.Save([null!]), "Null rule rejected");
        Check(!files.FileExists(path), "Null input creates no JSON");
        repo.Save([rule]);
        var previousJson = files.ReadAllText(path);
        Throws<ArgumentException>(() => repo.Save([invalid]), "Invalid update rejected");
        Check(files.ReadAllText(path) == previousJson, "Invalid update preserves exact previous JSON");
        Check(!files.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any(), "Invalid update creates no temporary file");
        var loaded = files.RuleRepository(path).Load().Single();
        Check(loaded.Id == rule.Id && loaded.Extensions.SequenceEqual([".pdf"]), "Create and reload");
        loaded.Name = "Düzenlenen kural";
        loaded.IsActive = false;
        repo.Save([loaded]);
        Check(repo.Load().Single().Name == loaded.Name && !repo.Load().Single().IsActive, "Edit and deactivate");
        repo.Save([]);
        Check(repo.Load().Count == 0, "Delete and reload");
        files.WriteAllText(path, "{ broken");
        Throws<JsonException>(() => repo.Load(), "Broken JSON");
        Check(files.ReadAllText(path) == "{ broken", "Corrupt data preserved");
        files.WriteAllText(path, "null");
        Throws<JsonException>(() => repo.Load(), "Null JSON");
        files.WriteAllText(path, "[null]");
        Throws<JsonException>(() => repo.Load(), "Null entry");
        files.WriteAllText(path, "[{}]");
        Throws<JsonException>(() => repo.Load(), "Invalid entry");
        Throws<ArgumentException>(() => repo.Save([rule, rule]), "Duplicate IDs");
        Throws<IOException>(() => repo.Save([rule]), "Invalid loaded JSON cannot be overwritten");
        files.WriteAllText(path, previousJson);
        repo.Load();
        repo.Save([rule]);
        Check(!files.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any(), "No leftover temp file");
        using (var locked = files.OpenExclusiveRead(path))
        {
            bool rejected = false;
            try { repo.Save([]); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { rejected = true; }
            Check(rejected, "Failed save reports file lock");
        }
        Check(repo.Load().Single().Id == rule.Id, "Failed save preserves previous JSON");
        Check(!files.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any(), "Failed save removes temp file");
        var blocked = files.RuleRepository(root); // Dosya yerine klasör: erişim hatası yutulmamalı.
        Throws<UnauthorizedAccessException>(() => blocked.Load(), "Storage access failure");
    }

    private static void TestMultipleValues(string root)
    {
        var rule = new OrganizationRule
        {
            Name = "Dersler", TargetFolder = root,
            Keywords = ["lecture", "ders"], Extensions = [".pdf", "pptx"]
        };
        var matcher = new RuleMatchingService();
        FileItem File(string name, string extension) => new() { Name = name, Extension = extension };
        Check(matcher.Matches(File("LECTURE.PDF", ".PDF"), rule), "First keyword and first extension");
        Check(matcher.Matches(File("ders.pptx", ".pptx"), rule), "Second keyword and second extension");
        Check(matcher.Matches(File("ders.pdf", ".pdf"), rule), "OR within groups");
        Check(!matcher.Matches(File("notes.pdf", ".pdf"), rule), "AND requires name group");
        Check(!matcher.Matches(File("lecture.txt", ".txt"), rule), "AND requires extension group");
        rule.IsActive = false;
        Check(!matcher.Matches(File("ders.pdf", ".pdf"), rule), "Multi-value inactive rule");
        rule.IsActive = true;
        var repo = files.RuleRepository(Path.Combine(root, "multiple.json"));
        repo.Save([rule]);
        var reloaded = repo.Load().Single();
        Check(reloaded.Keywords.SequenceEqual(rule.Keywords) && reloaded.Extensions.SequenceEqual([".pdf", ".pptx"]), "Multi-value JSON roundtrip");
        Check(matcher.Matches(File("ders.PPTX", ".PPTX"), reloaded), "Reloaded OR matching");
        reloaded.Keywords = [" "];
        Check(RuleValidation.GetError(reloaded) is not null, "Blank keyword list item rejected");
        reloaded.Keywords = [];
        reloaded.Extensions = [""];
        Check(RuleValidation.GetError(reloaded) is not null, "Blank extension list item rejected");
    }

    private static void TestSorting()
    {
        var sorter = new FileSortingService();
        var files = SortItems();
        foreach (var column in Enum.GetValues<FileSortColumn>())
        {
            var ascending = sorter.Sort(files, column, false);
            var descending = sorter.Sort(files, column, true);
            Check(ascending.Select(f => f.Name).SequenceEqual(descending.AsEnumerable().Reverse().Select(f => f.Name)), column + " bidirectional sorting");
        }
        Check(sorter.Sort(files, FileSortColumn.Size, false).Select(f => f.SizeInBytes).SequenceEqual([2048L, 10240L, 1048576L]), "Numeric size sort across KB/MB");
        Check(sorter.Sort(files, FileSortColumn.LastModified, false).Select(f => f.Name).SequenceEqual(["a.txt", "b.docx", "c.pdf"]), "Chronological date sort");
        Check(sorter.Sort([], FileSortColumn.Size, false).Count == 0, "Empty sorting");
        Check(files[0].Name == "c.pdf", "Sorting does not mutate original list");
    }

    private static List<FileItem> SortItems() =>
    [
        new() { Name = "c.pdf", Extension = ".pdf", SizeInBytes = 2048, LastModified = new DateTime(2026, 2, 1), FullPath = @"C:\z\c.pdf" },
        new() { Name = "a.txt", Extension = ".txt", SizeInBytes = 10240, LastModified = new DateTime(2025, 12, 31), FullPath = @"C:\a\a.txt" },
        new() { Name = "b.docx", Extension = ".docx", SizeInBytes = 1048576, LastModified = new DateTime(2026, 1, 2), FullPath = @"C:\m\b.docx" }
    ];

    private static void TestScanning(string root)
    {
        var folder = Path.Combine(root, "scan");
        files.CreateDirectory(folder);
        var metadata = new Dictionary<string, FileAttributes>(StringComparer.OrdinalIgnoreCase);
        var service = new FileListingService(path => files.ReadAttributes(path)
            | (metadata.TryGetValue(path, out var simulated) ? simulated : 0));
        Check(service.Scan(folder, new()).Files.Count == 0, "Empty directory");
        var nested = files.CreateDirectory(Path.Combine(folder, "child")).FullName;
        files.WriteAllText(Path.Combine(nested, "child.pdf"), "nested");
        var visible = Path.Combine(folder, "visible.PDF");
        files.WriteAllBytes(visible, new byte[2048]);
        var hidden = Path.Combine(folder, "hidden.txt");
        files.WriteAllText(hidden, "hidden");
        metadata[hidden] = FileAttributes.Hidden;
        var system = Path.Combine(folder, "system.txt");
        files.WriteAllText(system, "system");
        metadata[system] = FileAttributes.System;
        var hiddenDirectory = files.CreateDirectory(Path.Combine(folder, "hidden-child"));
        files.WriteAllText(Path.Combine(hiddenDirectory.FullName, "secret.txt"), "hidden child");
        metadata[hiddenDirectory.FullName] = FileAttributes.Hidden;
        var direct = service.Scan(folder, new());
        Check(direct.Files.Count == 1, "Default hidden/system exclusion and no recursion");
        var item = direct.Files.Single();
        Check(item.SizeInBytes == 2048 && item.Extension == ".PDF" && item.Location == folder && item.LastModified != default, "Metadata and location");
        Check(service.Scan(folder, new(true)).Files.Count == 3, "Show hidden/system");
        Check(service.Scan(folder, new(false, true)).Files.Count == 2, "Recursive with hidden folder exclusion");
        Check(service.Scan(folder, new(true, true)).Files.Count == 5, "Recursive with all hidden");
        Check(files.ReadAllBytes(visible).Length == 2048, "Read-only scan");
        Throws<DirectoryNotFoundException>(() => service.Scan(Path.Combine(folder, "missing"), new()), "Missing root");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Throws<OperationCanceledException>(() => service.Scan(folder, new(), cancellation.Token), "Cancelled scan");
    }

    private static void TestLegacyJson(string root)
    {
        var path = Path.Combine(root, "legacy.json");
        var id = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new[] { new
        {
            Id = id, Name = "Eski kural", TargetFolder = root, IsActive = false,
            NameContains = "dekont", Extension = "PDF", SizeInBytes = 1025,
            SizeComparison = 0, ModifiedDate = new DateTime(2026, 1, 1), DateComparison = 1
        } });
        files.WriteAllText(path, json);
        var repo = files.RuleRepository(path);
        var loaded = repo.Load().Single();
        Check(loaded.Id == id && !loaded.IsActive && loaded.SizeInBytes == 1025 && loaded.ModifiedDate == new DateTime(2026, 1, 1), "Legacy metadata preserved");
        Check(loaded.Keywords.SequenceEqual(["dekont"]) && loaded.Extensions.SequenceEqual([".pdf"]), "Legacy fields migrated to lists");
        Check(files.ReadAllText(path) == json, "Loading legacy JSON does not rewrite file");
        repo.Save([loaded]);
        Check(repo.Load().Single().Id == id, "Legacy normalized JSON reloads");
        var mixed = Rule(root);
        mixed.Keywords = ["ders"];
        mixed.NameContains = "lecture";
        mixed.Extensions = [".PDF", "pptx"];
        repo.Save([mixed]);
        Check(repo.Load().Single().Extensions.SequenceEqual([".pdf", ".pptx"]), "Mixed schema merges and deduplicates extensions");
        Check(repo.Load().Single().Keywords.SequenceEqual(["ders", "lecture"]), "Mixed schema preserves both keyword fields");
    }
}
