using Sift.Models;

namespace Sift.Services;

public static class RuleValues
{
    public static string NormalizeExtension(string value)
    {
        value = value.Trim();
        return (value.StartsWith('.') ? value : "." + value).ToLowerInvariant();
    }

    public static bool IsValidExtension(string value)
    {
        string extension = NormalizeExtension(value)[1..];
        return extension.Length > 0 && !extension.Contains('.') && extension.IndexOfAny([',', ';']) < 0
            && extension.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !extension.Any(char.IsWhiteSpace);
    }

    public static List<string> GetKeywords(OrganizationRule rule) => rule.Keywords
        .Concat(rule.NameContains is null ? [] : new[] { rule.NameContains })
        .Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static List<string> GetExtensions(OrganizationRule rule) => rule.Extensions
        .Concat(rule.Extension is null ? [] : new[] { rule.Extension })
        .Select(NormalizeExtension).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // Yeni nesne döndürür: kayıt başarısızsa ekrandaki kural değiştirilmez.
    public static OrganizationRule Normalize(OrganizationRule rule) => new()
    {
        Id = rule.Id, Name = rule.Name, TargetFolder = rule.TargetFolder, IsActive = rule.IsActive,
        Keywords = GetKeywords(rule), Extensions = GetExtensions(rule),
        SizeInBytes = rule.SizeInBytes, SizeComparison = rule.SizeComparison,
        ModifiedDate = rule.ModifiedDate, DateComparison = rule.DateComparison
    };
}
