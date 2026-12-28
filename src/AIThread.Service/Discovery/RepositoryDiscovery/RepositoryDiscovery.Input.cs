using System.Security.Cryptography;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using AIThread.Service.Workspace;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    // Hash only the facts relevant to this edge. Unrelated edits in a provider should not spend another model call.
    private static DiscoveryInput Input(State state, Entry root, RepositoryLink row, string binding)
    {
        var source = state.Entries[row.SourceId];
        var team = root.Preferences.UseTeam ? source.Team.FirstOrDefault(t => Eq.Equals(t.Name, row.Hint.Name)) : null;
        var remote = ProjectKeyResolver.NormalizeRemoteUrl(row.Hint.Remote);
        var expected = row.Hint.Contracts.ToHashSet(Eq);
        var candidates = row.Candidates.Select(candidate =>
        {
            if (candidate.ProjectId is not Guid id)
                return new DiscoveryMatch(null, candidate.Name, false, false, false, true, [], []);
            var entry = state.Entries[id];
            var node = entry.Owner;
            var profile = entry.Profile;
            var byTeam = team != null && Eq.Equals(team.TargetKey, node.Key);
            var identity = remote != null ? Eq.Equals(remote, node.Key) :
                RepositoryFolders.Matches(row.Hint.Name, node.Name) ||
                profile?.Names.Any(name => RepositoryFolders.Matches(row.Hint.Name, name)) == true;
            var matches = profile?.Contracts.Where(expected.Contains).Order(Eq).ToArray() ?? [];
            var providers = profile?.Providers?.Where(s => s.Contract != null && expected.Contains(s.Contract))
                .OrderBy(s => s.Path, Eq).ThenBy(s => s.Line).ThenBy(s => s.Kind).ToArray() ?? [];
            return new DiscoveryMatch(id, node.Name, identity, byTeam, Directory.Exists(node.Root),
                entry.Dirty || profile?.Partial != false || profile.Providers == null, matches, providers);
        }).ToArray();
        var hint = row.Hint with { Sites = row.Hint.Sites?.OrderBy(s => s.Path, Eq).ThenBy(s => s.Line).ThenBy(s => s.Kind).ToArray() };
        var partial = source.Dirty || source.Profile?.Partial != false || !Directory.Exists(source.Owner.Root) || row.Status == "missing";
        var allowMemory = root == source || root.Choices.Any(c => c.Context && c.Store == binding && Target(state, c) == source);
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            source.Owner, hint, candidates, partial, allowMemory, binding, root.Preferences.UseTeam, team,
            Targets = row.Candidates.Select(c => new { c.Path, Key = c.ProjectId is Guid id ? state.Entries[id].Owner.Key : null })
        })));
        return new(row.SourceId, row.SourceName, hint, candidates, partial, team != null, fingerprint, allowMemory, source.Owner.Key);
    }
}
