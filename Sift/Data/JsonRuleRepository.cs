using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Sift.Models;
using Sift.Services;

namespace Sift.Data;

public sealed class JsonRuleRepository : IRuleRepository
{
    public static string DefaultFilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sift", "rules.json");
    private readonly string filePath;
    private readonly IJsonFileStore fileStore;
    private readonly object sync = new();
    private bool loaded, blocked;
    private string? expectedJson;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public JsonRuleRepository(string? filePath = null, IJsonFileStore? fileStore = null)
    {
        this.filePath = Path.GetFullPath(filePath ?? DefaultFilePath);
        this.fileStore = fileStore ?? new JsonFileStore();
    }

    // Background readers must not advance the editor's expected disk version.
    public JsonRuleRepository CreateEditingSession() => new(filePath, fileStore);

    private string? Read()
    {
        try { return fileStore.ReadAllText(filePath); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public List<OrganizationRule> Load()
    {
        lock (sync)
        {
            try
            {
                string? json = Read();
                var rules = Parse(json);
                expectedJson = json;
                loaded = true;
                blocked = false;
                return rules;
            }
            catch { blocked = true; throw; }
        }
    }

    private static List<OrganizationRule> Parse(string? json)
    {
        if (json is null) return [];
        var rules = JsonSerializer.Deserialize<List<OrganizationRule>>(json, Options)
            ?? throw new JsonException("The rules list cannot be a null JSON value.");
        if (rules.Any(rule => rule is null || RuleValidation.GetError(rule) is not null)
            || rules.Select(r => r.Id).Distinct().Count() != rules.Count)
            throw new JsonException("The rules file contains invalid or duplicate records.");
        return rules.Select(RuleValues.Normalize).ToList();
    }

    public void Save(IReadOnlyCollection<OrganizationRule> rules)
    {
        if (rules.Any(r => r is null || RuleValidation.GetError(r) is not null) || rules.Select(r => r.Id).Distinct().Count() != rules.Count)
            throw new ArgumentException("Invalid rules list.", nameof(rules));
        lock (sync)
        {
            if (blocked) throw new IOException("Rules are read-only after a storage error or external change. Reload before editing.");
            try
            {
                // Cooperative writers serialize the entire compare-and-replace sequence.
                string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(filePath.ToUpperInvariant())));
                using var mutex = new Mutex(false, @"Local\Sift.Rules." + key);
                bool acquired;
                try { acquired = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new IOException("Another Sift process is saving rules. Reload and try again.");
                try
                {
                    if (!loaded) Load();
                    VerifyVersion();
                    Write(rules);
                }
                finally { mutex.ReleaseMutex(); }
            }
            catch { blocked = true; throw; }
        }
    }

    private void VerifyVersion()
    {
        // Exact text comparison also detects whitespace changes and deletion/creation.
        if (!string.Equals(Read(), expectedJson, StringComparison.Ordinal))
            throw new IOException("The rules file changed outside this editor. It was not overwritten. Reload to view the current file.");
    }

    private void Write(IReadOnlyCollection<OrganizationRule> rules)
    {
        fileStore.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool temporaryCreated = false;
        try
        {
            string json = JsonSerializer.Serialize(rules.Select(RuleValues.Normalize).ToList(), Options);
            fileStore.WriteNewText(temporaryPath, json);
            temporaryCreated = true;
            VerifyVersion();
            fileStore.ReplaceFile(temporaryPath, filePath);
            expectedJson = json;
        }
        finally { if (temporaryCreated) fileStore.DeleteIfExists(temporaryPath); }
    }
}
