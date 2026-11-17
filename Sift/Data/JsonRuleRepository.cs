using System.Text.Json;
using Sift.Models;
using Sift.Services;

namespace Sift.Data;

public sealed class JsonRuleRepository : IRuleRepository
{
    public static string DefaultFilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sift", "rules.json");
    private readonly string filePath;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public JsonRuleRepository(string? filePath = null) => this.filePath = filePath ?? DefaultFilePath;

    public List<OrganizationRule> Load()
    {
        string json;
        try { json = File.ReadAllText(filePath); }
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
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        var temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(rules.Select(RuleValues.Normalize).ToList(), Options));
            File.Move(temporaryPath, filePath, true);
        }
        finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
    }
}
