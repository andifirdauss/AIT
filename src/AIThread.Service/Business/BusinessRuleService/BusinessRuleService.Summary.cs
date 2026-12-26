using AIThread.Common.DTOs;
using AIThread.Common.Entities;

namespace AIThread.Service.Business;

public sealed partial class BusinessRuleService
{
    private static BusinessRuleDto Summary(BusinessPage page, int version, BusinessRules.Rule rule, HashSet<string>? active)
    {
        var linked = new List<string>();
        var missing = new List<string>();
        if (active is not null && !rule.Duplicate)
            foreach (var number in BusinessRules.Tests(rule.Text))
                (active.Contains(number) ? linked : missing).Add(number);
        return new BusinessRuleDto(page.Id, page.Title, page.Module, version, rule.Id, rule.Text,
            version != page.Version, rule.Duplicate, linked, missing);
    }
}
