using Sift.Models;

namespace Sift.Data;

public interface IRuleRepository
{
    List<OrganizationRule> Load();
    void Save(IReadOnlyCollection<OrganizationRule> rules);
}
