using Sift.Models;

namespace Sift.Services;

public static class RuleValidation
{
    public static string? GetError(OrganizationRule rule)
    {
        if (rule.Id == Guid.Empty) return "The rule ID is invalid.";
        if (string.IsNullOrWhiteSpace(rule.Name)) return "Enter a rule name.";
        if (string.IsNullOrWhiteSpace(rule.TargetFolder) || !Path.IsPathFullyQualified(rule.TargetFolder)
            || rule.TargetFolder.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return "Choose a valid full destination folder path.";
        return GetConditionsError(rule);
    }

    public static string? GetConditionsError(OrganizationRule rule)
    {
        if (rule.NameContains is not null && string.IsNullOrWhiteSpace(rule.NameContains)) return "Enter a keyword to match.";
        if (rule.Keywords is null || rule.Extensions is null) return "The condition lists are invalid.";
        if (rule.Keywords.Any(string.IsNullOrWhiteSpace)) return "Keywords cannot be empty.";
        if (rule.Extensions.Any(v => string.IsNullOrWhiteSpace(v) || !RuleValues.IsValidExtension(v))
            || (rule.Extension is not null && !RuleValues.IsValidExtension(rule.Extension)))
            return "Enter each extension separately, such as pdf or .pdf.";
        if (rule.SizeInBytes < 0 || !Enum.IsDefined(rule.SizeComparison) || !Enum.IsDefined(rule.DateComparison)) return "The size or comparison value is invalid.";
        if (rule.Keywords.Count == 0 && rule.Extensions.Count == 0 && rule.NameContains is null && rule.Extension is null && rule.SizeInBytes is null && rule.ModifiedDate is null)
            return "Enable at least one condition.";
        return null;
    }
}
