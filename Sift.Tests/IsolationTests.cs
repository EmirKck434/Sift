using Sift.Models;
using Sift.Data;

namespace Sift.Tests;

internal static partial class Program
{
    private static void TestWorkspaceGuards(string root)
    {
        string outside = Path.Combine(Path.GetDirectoryName(root)!, "outside.txt");
        string traversal = Path.Combine(root, "..", "outside.txt");
        string sibling = root + "-sibling" + Path.DirectorySeparatorChar + "outside.txt";
        // Dışarıda dosya oluşturulmaz: korumanın dosya sistemine ulaşmadan reddetmesi beklenir.
        foreach (var path in new[]
        {
            outside, traversal, sibling, "relative.txt", @"\\server\share\outside.txt",
            Path.Combine(root, "file.txt:stream"), Path.Combine(root, ".. ", "outside.txt"), Path.Combine(root, "CON")
        })
        {
            Throws<InvalidOperationException>(() => files.WriteAllText(path, "blocked"), "Outside write rejected");
            Throws<InvalidOperationException>(() => files.DeleteFile(path), "Outside delete rejected");
            Throws<InvalidOperationException>(() => files.RuleRepository(path), "Outside repository rejected");
        }
        string owned = Path.Combine(root, "guard-owned.txt");
        files.WriteAllText(owned, "owned");
        Check(files.ReadAllText(owned) == "owned", "Owned fixture readable");
        var moveStorage = files.CreateMoveStore();
        var dummySnapshot = new FileSnapshot(0, DateTime.UnixEpoch, DateTime.UnixEpoch, "", FileAttributes.Normal);
        Throws<InvalidOperationException>(() => moveStorage.OpenVerifiedMove(owned, outside, root, dummySnapshot, default),
            "Move session destination cannot escape workspace");
        Throws<InvalidOperationException>(() => moveStorage.OpenVerifiedMove(outside, owned, root, dummySnapshot, default),
            "Move session source cannot escape workspace");
        Throws<InvalidOperationException>(() => moveStorage.OpenVerifiedMove(owned, Path.Combine(root, "inside.txt"), Path.GetDirectoryName(root)!, dummySnapshot, default),
            "Move session selected folder cannot escape workspace");
        files.DeleteFile(owned);
        Check(!files.FileExists(owned), "Owned fixture deletion allowed");
        Throws<InvalidOperationException>(() => files.DeleteFile(Path.Combine(root, "not-created.txt")), "Unowned entry deletion rejected");

        files.WriteAllText(owned, "first");
        files.WriteAllText(owned, "replacement");
        Check(files.ReadAllText(owned) == "replacement", "Owned file replaced without in-place truncation");
        Throws<NotSupportedException>(() => files.SetAttributes(owned, FileAttributes.Hidden), "Unverifiable metadata mutation refused");
        var storage = files.CreateJsonFileStore();
        Throws<IOException>(() => storage.WriteNewText(owned, "must not truncate"), "CreateNew refuses existing entry");
        Check(files.ReadAllText(owned) == "replacement", "CreateNew collision preserves existing contents");
        Throws<InvalidOperationException>(() => storage.CreateDirectory(outside), "JSON directory creation cannot escape root");
        Throws<InvalidOperationException>(() => storage.WriteNewText(outside, "blocked"), "JSON temporary write cannot escape root");
        Throws<InvalidOperationException>(() => storage.ReplaceFile(owned, outside), "JSON replace destination cannot escape root");
        Throws<InvalidOperationException>(() => storage.ReplaceFile(outside, owned), "JSON replace source cannot escape root");
        Throws<InvalidOperationException>(() => storage.DeleteIfExists(outside), "JSON cleanup cannot escape root");

        var recording = new RecordingFileStore(storage);
        var repository = new JsonRuleRepository(Path.Combine(root, "scoped-json.json"), recording);
        repository.Save([Rule(root)]);
        Check(recording.Operations.Select(o => o.Kind).SequenceEqual(["directory", "new", "replace", "delete"]), "All JSON mutation steps use scoped storage");
        Check(recording.Operations.All(o => o.Paths.All(path => files.EnsureOwnedPath(path) == Path.GetFullPath(path))), "Every JSON mutation path remains in workspace");
        Check(!files.EnumerateFiles(root, "*.tmp").Any(), "Successful JSON save cleans temporary entry");
    }

    private static void TestPriorityPersistence(string root)
    {
        var repository = files.RuleRepository(Path.Combine(root, "logic-priority.json"));
        var first = Rule(root);
        var second = Rule(root);
        second.Name = "Second";
        repository.Save([first, second]);
        Check(repository.Load().Select(r => r.Id).SequenceEqual([first.Id, second.Id]), "Original priority reloads");
        repository.Save([second, first]);
        Check(repository.Load().Select(r => r.Id).SequenceEqual([second.Id, first.Id]), "Reordered priority reloads without UI");
    }

    private sealed class RecordingFileStore(IJsonFileStore inner) : IJsonFileStore
    {
        public List<(string Kind, string[] Paths)> Operations { get; } = [];
        public string ReadAllText(string path) => inner.ReadAllText(path);
        public void CreateDirectory(string path)
        {
            Operations.Add(("directory", [path]));
            inner.CreateDirectory(path);
        }
        public void WriteNewText(string path, string contents)
        {
            Operations.Add(("new", [path]));
            inner.WriteNewText(path, contents);
        }
        public void ReplaceFile(string source, string destination)
        {
            Operations.Add(("replace", [source, destination]));
            inner.ReplaceFile(source, destination);
        }
        public void DeleteIfExists(string path)
        {
            Operations.Add(("delete", [path]));
            inner.DeleteIfExists(path);
        }
    }
}
