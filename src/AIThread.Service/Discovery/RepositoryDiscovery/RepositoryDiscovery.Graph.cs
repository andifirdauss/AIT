using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    // Breadth-first keeps the shortest path. A diamond is not a cycle: track ancestors separately.
    private static IEnumerable<(Entry Source, int Depth, Guid[] Ancestors)> Graph(State state, Guid root)
    {
        var seen = new HashSet<Guid> { root };
        var queue = new Queue<(Entry, Guid[])>();
        queue.Enqueue((state.Entries[root], [root]));
        while (queue.TryDequeue(out var current))
        {
            var (entry, ancestors) = current;
            yield return (entry, ancestors.Length, ancestors);
            if (ancestors.Length == 3) continue;
            foreach (var choice in entry.Choices)
                if (Target(state, choice) is { } next && seen.Add(next.Owner.Id))
                    queue.Enqueue((next, [.. ancestors, next.Owner.Id]));
        }
    }
}
