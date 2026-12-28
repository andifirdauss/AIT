using AIThread.Service.Workspace;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private static RepositoryCandidate[] Candidates(State state, Entry source, IntegrationHint hint, TeamIntegration? team, HashSet<string> folders)
    {
        var result = new List<RepositoryCandidate>();
        var remoteKey = ProjectKeyResolver.NormalizeRemoteUrl(hint.Remote);
        foreach (var target in state.Entries.Values)
        {
            var node = target.Owner;
            if (node.Id == source.Owner.Id || Eq.Equals(node.Root, source.Owner.Root) ||
                !string.IsNullOrWhiteSpace(node.Key) && Eq.Equals(node.Key, source.Owner.Key)) continue;
            var key = Eq.Equals(node.Key, team?.TargetKey) || Eq.Equals(node.Key, remoteKey);
            var matches = target.Profile is null ? 0 : hint.Contracts.Intersect(target.Profile.Contracts, Eq).Count();
            var named = RepositoryFolders.Matches(hint.Name, node.Name) || target.Profile?.Names.Any(n => RepositoryFolders.Matches(hint.Name, n)) == true;
            if (!key && matches == 0 && !named) continue;
            var reason = key ? Lang.T("Kunci proyek cocok", "Matching project key") : matches > 0 ? Lang.T("Kontrak cocok", "Matching contract") : Lang.T("Nama cocok", "Matching name");
            result.Add(new(node.Name, node.Id, node.Root, reason, matches));
        }
        foreach (var folder in folders)
        {
            var name = Path.GetFileName(folder);
            if (RepositoryFolders.Matches(hint.Name, name) || hint.Remote != null && RepositoryFolders.Matches(hint.Remote, name))
                result.Add(new(name, null, folder, Lang.T("Nama folder cocok", "Matching folder name"), 0));
        }
        return result.OrderByDescending(c => c.Matches).ThenByDescending(c => c.ProjectId.HasValue).ThenBy(c => c.Name, Eq).ThenBy(c => c.Path, Eq).ToArray();
    }
}
