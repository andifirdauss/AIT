using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    // Unlike a Discovery report, this never scans a workspace, loads team suggestions, or follows a second hop.
    // A provider needs the reverse edge: it is usually the consumer that registered the integration.
    public async Task<ImpactScope?> ImpactScopeAsync(Guid id, CancellationToken ct)
    {
        State state;
        await _gate.WaitAsync(ct);
        try { state = await LoadAsync(ct); }
        finally { _gate.Release(); }
        if (!state.Entries.TryGetValue(id, out var source)) return null;
        static ImpactProject Project(Node n) => new(n.Id, n.Name, n.Key, n.Root);
        var linked = new Dictionary<Guid, ImpactProject>();
        var unavailable = new HashSet<string>(Eq);
        foreach (var entry in state.Entries.Values)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var choice in entry.Choices)
            {
                if (choice.Status == "linked" && Target(state, choice) is { } target)
                {
                    var other = entry == source ? target : target == source ? entry : null;
                    if (other != null && other != source) linked.TryAdd(other.Owner.Id, Project(other.Owner));
                }
                else if (entry == source && choice.Status is "linked" or "remote" or "unavailable" or "external")
                    unavailable.Add(choice.Hint.Name);
            }
        }
        return new(Project(source.Owner), linked.Values.OrderBy(x => x.Name, Eq).ThenBy(x => x.Id).ToArray(),
            unavailable.Order(Eq).ToArray(), state.Entries.Values.Select(e => e.Owner.Root).ToArray());
    }
}
