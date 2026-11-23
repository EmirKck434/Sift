using System.Text.Json;
using Sift.Data;
using Sift.Models;

namespace Sift.Tests;

// Pure in-memory fixtures: no user files, permissions, UI or native file operations.
internal static class RulesProtectionTests
{
    public static void Run(Action<bool, string> check)
    {
        string path = Path.Combine(Path.GetTempPath(), "Sift-Rules-Logic-" + Guid.NewGuid().ToString("N"), "rules.json");
        var store = new MemoryStore();
        var repo = new JsonRuleRepository(path, store);
        OrganizationRule Rule(string name) => new() { Name = name, TargetFolder = Path.GetTempPath(), Extension = "pdf" };
        void Reject(Action action, string message)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { check(true, message); return; }
            check(false, message);
        }

        check(repo.Load().Count == 0, "Missing file loads as an empty list");
        var original = Rule("Original");
        repo.Save([original]);
        repo.Save([original]);
        check(repo.Load().Single().Id == original.Id, "Unchanged file supports repeated saves");
        string saved = store.Json!;
        store.Json = saved + "\n";
        Reject(() => repo.Save([]), "Even whitespace-only external changes block save");
        check(store.Json == saved + "\n", "External contents preserved exactly");
        store.Json = saved;
        Reject(() => repo.Save([]), "Conflict remains read-only until explicit reload");
        repo.Load();
        repo.Save([original]);
        check(store.Json == saved, "Reload restores normal saving");

        store.Json = "{ broken";
        Reject(() => repo.Save([]), "Corruption after load blocks save");
        Reject(() => repo.Load(), "Reload rejects damaged JSON");
        Reject(() => repo.Save([]), "Failed reload does not enable writes");
        check(store.Json == "{ broken", "Damaged JSON is not repaired or erased");
        store.Json = saved;
        repo.Load();
        store.Json = null;
        Reject(() => repo.Save([]), "Deletion after load blocks save");
        check(store.Json is null, "Deleted file is not silently recreated");
        repo.Load();
        store.Json = saved;
        Reject(() => repo.Save([]), "Creation after a missing-file load blocks save");

        repo.Load();
        store.DenyRead = true;
        Reject(() => repo.Save([]), "Inaccessible file blocks saving");
        store.DenyRead = false;
        check(store.Json == saved, "Read failure preserves contents");
        Reject(() => repo.Save([]), "Access failure requires reload");
        repo.Load();
        store.DenyWrite = true;
        Reject(() => repo.Save([]), "Temporary write failure is reported");
        store.DenyWrite = false;
        check(store.Json == saved, "Write failure preserves the current file");
        repo.Load();
        store.AfterWrite = () => store.Json = saved + " ";
        Reject(() => repo.Save([]), "External change during temporary write is detected");
        check(store.Json == saved + " " && store.Temporary is null, "Late conflict preserves external data and cleans only its own temporary entry");

        store.AfterWrite = null;
        repo.Load();
        var editor = repo.CreateEditingSession();
        editor.Load();
        store.Json = saved;
        repo.Load(); // A background read must not advance the editor's version.
        Reject(() => editor.Save([]), "Background reads cannot refresh the editor's expected version");
        var first = new JsonRuleRepository(path, store);
        var second = new JsonRuleRepository(path, store);
        first.Load(); second.Load();
        first.Save([Rule("New")]);
        string newer = store.Json!;
        Reject(() => second.Save([]), "A stale second repository cannot overwrite the first writer");
        check(store.Json == newer, "Cooperative writer's new rules are preserved");

        var legacy = Rule("Eski kural");
        store.Json = JsonSerializer.Serialize(new[] { legacy });
        string legacyJson = store.Json;
        var loaded = second.Load().Single();
        check(store.Json == legacyJson && loaded.Name == legacy.Name && loaded.Extensions.SequenceEqual([".pdf"]),
            "Legacy single-extension data and user names load without rewriting");
        second.Save([loaded]);
        check(second.Load().Single().Id == legacy.Id, "Legacy data saves and reloads with its identity intact");
    }

    private sealed class MemoryStore : IJsonFileStore
    {
        public string? Json, Temporary;
        public bool DenyRead, DenyWrite;
        public Action? AfterWrite;
        public string ReadAllText(string path)
        {
            if (DenyRead) throw new UnauthorizedAccessException("Simulated read failure.");
            return Json ?? throw new FileNotFoundException();
        }
        public void CreateDirectory(string path) { }
        public void WriteNewText(string path, string contents)
        {
            if (DenyWrite) throw new IOException("Simulated write failure.");
            Temporary = contents;
            AfterWrite?.Invoke();
        }
        public void ReplaceFile(string source, string destination) { Json = Temporary; Temporary = null; }
        public void DeleteIfExists(string path) => Temporary = null;
    }
}
