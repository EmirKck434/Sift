using System.Text.Json.Serialization;

namespace Sift.Models;

public enum SizeComparison { GreaterThan, LessThan }
public enum DateComparison { Before, After }

public sealed class OrganizationRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string TargetFolder { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public List<string> Keywords { get; set; } = [];
    public List<string> Extensions { get; set; } = [];
    // Eski JSON kayıtlarını okuyabilmek için korunur; yeni kayıtlarda listelere dönüştürülür.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameContains { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Extension { get; set; }
    public long? SizeInBytes { get; set; }
    public SizeComparison SizeComparison { get; set; }
    public DateTime? ModifiedDate { get; set; }
    public DateComparison DateComparison { get; set; }
}
