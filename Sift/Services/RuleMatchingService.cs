using Sift.Models;

namespace Sift.Services;

public sealed class RuleMatchingService
{
    public bool Matches(FileItem file, OrganizationRule rule)
    {
        if (!rule.IsActive || RuleValidation.GetError(rule) is not null) return false;
        return MatchesConditions(file, rule);
    }

    // Önizleme hedef hatalarını ayrıca gösterebilmek için yalnızca koşulları sınar.
    public bool MatchesConditions(FileItem file, OrganizationRule rule)
    {
        if (!rule.IsActive || RuleValidation.GetConditionsError(rule) is not null) return false;
        var keywords = RuleValues.GetKeywords(rule);
        var extensions = RuleValues.GetExtensions(rule);
        if (keywords.Count > 0 && !keywords.Any(word => file.Name.Contains(word, StringComparison.OrdinalIgnoreCase))) return false;
        if (extensions.Count > 0 && !extensions.Contains(RuleValues.NormalizeExtension(file.Extension), StringComparer.OrdinalIgnoreCase)) return false;
        if (rule.SizeInBytes is long size && !(rule.SizeComparison == SizeComparison.GreaterThan ? file.SizeInBytes > size : file.SizeInBytes < size)) return false;
        // Tarihler saatten bağımsız takvim günleri olarak karşılaştırılır.
        if (rule.ModifiedDate is DateTime date && !(rule.DateComparison == DateComparison.Before ? file.LastModified.Date < date.Date : file.LastModified.Date > date.Date)) return false;
        return true;
    }
}
