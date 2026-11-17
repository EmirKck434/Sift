using System.Text.Json;
using Sift.Models;
using Sift.Services;

namespace Sift.Data;

public sealed class JsonRuleRepository : IRuleRepository
{
    public static string DefaultFilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sift", "rules.json");
    private readonly string filePath;
    private readonly IJsonFileStore fileStore;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public JsonRuleRepository(string? filePath = null, IJsonFileStore? fileStore = null)
    {
        this.filePath = filePath ?? DefaultFilePath;
        this.fileStore = fileStore ?? new JsonFileStore();
    }

    public List<OrganizationRule> Load()
    {
        string json;
        try { json = fileStore.ReadAllText(filePath); }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        var rules = JsonSerializer.Deserialize<List<OrganizationRule>>(json, Options)
            ?? throw new JsonException("Kural listesi boş bir JSON değeri olamaz.");
        if (rules.Any(rule => rule is null || RuleValidation.GetError(rule) is not null)
            || rules.Select(r => r.Id).Distinct().Count() != rules.Count)
            throw new JsonException("Kural dosyasında geçersiz veya yinelenen kayıtlar var.");
        return rules.Select(RuleValues.Normalize).ToList();
    }

    public void Save(IReadOnlyCollection<OrganizationRule> rules)
    {
        if (rules.Any(r => r is null || RuleValidation.GetError(r) is not null) || rules.Select(r => r.Id).Distinct().Count() != rules.Count)
            throw new ArgumentException("Geçersiz kural listesi.", nameof(rules));
        fileStore.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        var temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool temporaryCreated = false;
        try
        {
            fileStore.WriteNewText(temporaryPath, JsonSerializer.Serialize(rules.Select(RuleValues.Normalize).ToList(), Options));
            temporaryCreated = true;
            fileStore.ReplaceFile(temporaryPath, filePath);
        }
        finally { if (temporaryCreated) fileStore.DeleteIfExists(temporaryPath); }
    }
}
