using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private static IEnumerable<IntegrationHint> Hints(Entry entry)
    {
        var seen = new HashSet<string>(Eq);
        foreach (var hint in entry.Profile?.Hints ?? [])
            if (seen.Add(hint.Name)) yield return hint;
        foreach (var team in entry.Team)
            if (seen.Add(team.Name)) yield return new(team.Name, "team", team.Verification, team.Contracts, team.Remote);
        foreach (var choice in entry.Choices)
            if (choice.Status != "ignore" && seen.Add(choice.Hint.Name)) yield return choice.Hint;
    }
}
