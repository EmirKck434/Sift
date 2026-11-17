using Sift.Models;

namespace Sift.Services;

public static class RuleValidation
{
    public static string? GetError(OrganizationRule rule)
    {
        if (rule.Id == Guid.Empty) return "Kural kimliği geçersiz.";
        if (string.IsNullOrWhiteSpace(rule.Name)) return "Kural adı girin.";
        if (string.IsNullOrWhiteSpace(rule.TargetFolder) || !Path.IsPathFullyQualified(rule.TargetFolder)
            || rule.TargetFolder.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return "Geçerli bir tam hedef klasör yolu seçin.";
        return GetConditionsError(rule);
    }

    public static string? GetConditionsError(OrganizationRule rule)
    {
        if (rule.NameContains is not null && string.IsNullOrWhiteSpace(rule.NameContains)) return "Aranacak kelimeyi girin.";
        if (rule.Keywords is null || rule.Extensions is null) return "Koşul listeleri geçersiz.";
        if (rule.Keywords.Any(string.IsNullOrWhiteSpace)) return "Boş anahtar kelime kullanılamaz.";
        if (rule.Extensions.Any(v => string.IsNullOrWhiteSpace(v) || !RuleValues.IsValidExtension(v))
            || (rule.Extension is not null && !RuleValues.IsValidExtension(rule.Extension)))
            return "Uzantıları pdf veya .pdf biçiminde ayrı ayrı girin.";
        if (rule.SizeInBytes < 0 || !Enum.IsDefined(rule.SizeComparison) || !Enum.IsDefined(rule.DateComparison)) return "Boyut veya karşılaştırma değeri geçersiz.";
        if (rule.Keywords.Count == 0 && rule.Extensions.Count == 0 && rule.NameContains is null && rule.Extension is null && rule.SizeInBytes is null && rule.ModifiedDate is null)
            return "En az bir koşul seçin.";
        return null;
    }
}
