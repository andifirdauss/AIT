using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task<DiscoveryReport> BuildAsync(State state, Entry root, string? once, CancellationToken ct)
    {
        var folders = new HashSet<string>(Eq);
        var partial = false;
        foreach (var path in state.Workspaces.Append(once).OfType<string>().Distinct(Eq))
        {
            try { folders.UnionWith(RepositoryFolders.Find(RepositoryFolders.Validate(path), ct)); }
            catch (InvalidOperationException) { partial = true; }
        }
        folders.ExceptWith(state.Entries.Values.Select(x => x.Owner.Root));
        var links = new List<RepositoryLink>();
        var available = false;
        var binding = StoreKey();
        foreach (var (source, depth, ancestors) in Graph(state, root.Owner.Id))
        {
            var node = source.Owner;
            if (await TeamAsync(source, ct)) available = true;
            partial |= source.Profile?.Partial != false || !Directory.Exists(node.Root);
            foreach (var hint in Hints(source))
            {
                ct.ThrowIfCancellationRequested();
                var choice = source.Choices.Find(x => Eq.Equals(x.Hint.Name, hint.Name));
                var team = source.Team.FirstOrDefault(x => Eq.Equals(x.Name, hint.Name));
                var target = choice is null ? null : Target(state, choice)?.Owner;
                var status = choice?.Status ?? "pending";
                if (status == "linked" && (target is null || !Directory.Exists(target.Root))) status = "missing";
                var evidence = hint with { Remote = choice?.Hint.Remote ?? hint.Remote ?? team?.Remote };
                var candidates = status is "linked" or "ignore" or "external" ? [] : Candidates(state, source, evidence, team, folders);
                links.Add(new(node.Id, node.Name, depth, evidence, status, target?.Id, target?.Name, choice?.Context == true && choice.Store == binding,
                    team != null, candidates, target != null && ancestors.Contains(target.Id)));
            }
        }
        return new(root.Owner.Id, root.Owner.Name, Path.GetDirectoryName(root.Owner.Root), state.Workspaces.ToArray(),
            links.ToArray(), partial, available, links.Any(x => x.Status is "pending" or "missing"));
    }
}
