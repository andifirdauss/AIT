using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task<DiscoveryReport> BuildAsync(State state, Entry root, string? once, CancellationToken ct,
        List<DiscoveryInput>? inputs = null)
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
        var unresolved = new List<DiscoveryEvidence>();
        var available = false;
        var binding = StoreKey();
        foreach (var (source, depth, ancestors) in Graph(state, root.Owner.Id))
        {
            var node = source.Owner;
            if (root.Preferences.UseTeam && await TeamAsync(source, ct)) available = true;
            if (!root.Preferences.UseTeam) { source.Team = []; available = store.IsExternal; }
            partial |= source.Dirty || source.Profile?.Partial != false || !Directory.Exists(node.Root);
            foreach (var site in source.Profile?.UnresolvedHttp ?? [])
            {
                if (unresolved.Count == 256) { partial = true; break; }
                unresolved.Add(new(node.Id, site.Path, site.Line, site.Kind, site.Contract));
            }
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
                var row = new RepositoryLink(node.Id, node.Name, depth, evidence, status, target?.Id, target?.Name, choice?.Context == true && choice.Store == binding,
                    team != null, candidates, target != null && ancestors.Contains(target.Id));
                if (root.Preferences.Enabled && status is "pending" or "missing")
                {
                    var input = Input(state, root, row, binding);
                    inputs?.Add(input);
                    var review = root.Reviews.Find(r => r.SourceId == node.Id && Eq.Equals(r.Name, hint.Name) && r.Fingerprint == input.Fingerprint);
                    if (review != null) row = row with { Advice = review.Advice, Rejected = review.Advice is null };
                }
                links.Add(row);
            }
        }
        return new(root.Owner.Id, root.Owner.Name, Path.GetDirectoryName(root.Owner.Root), state.Workspaces.ToArray(),
            links.ToArray(), partial, available, links.Any(x => x.Status is "pending" or "missing"), root.Preferences,
            _running.ContainsKey(root.Owner.Id), _failures.Contains(root.Owner.Id) ? Lang.T(
                "Sebagian integrasi belum dapat dianalisis. Tinjau bukti lokal atau coba lagi.",
                "Some integrations could not be analyzed. Review local evidence or try again.") : null, unresolved.ToArray());
    }
}
