using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using static AIThread.Service.Discovery.IntegrationConfidence;

namespace AIThread.Service.Discovery;

public sealed partial class IntegrationAdvisor
{
    private static DiscoveryEvidence[] Evidence(DiscoveryInput input, DiscoveryMatch? target)
    {
        var evidence = new List<DiscoveryEvidence>();
        var sites = input.Hint.Sites ?? [];
        void Add(Guid owner, IntegrationSite site) => evidence.Add(new(owner, site.Path, site.Line, site.Kind, site.Contract));

        // Keep a matched pair together even when there are many locations for the same contract.
        if (target?.ProjectId is Guid id)
        {
            foreach (var call in sites.Where(s => s.Kind == "call" && Mapped(s)).DistinctBy(s => s.Contract))
            {
                if (call.Contract == null || !target.Contracts.Contains(call.Contract)) continue;
                var route = target.Providers.FirstOrDefault(p => p.Kind == "route" && p.Contract == call.Contract && Mapped(p));
                if (route == null) continue;
                Add(input.SourceId, call);
                Add(id, route);
                if (evidence.Count == 6) break;
            }
        }
        foreach (var site in sites.Where(Mapped).OrderByDescending(s => s.Kind is "external" or "internal" or "call").Take(6))
            Add(input.SourceId, site);
        if (target?.ProjectId is Guid owner)
            foreach (var site in target.Providers.Where(p => p.Contract != null && input.Hint.Contracts.Contains(p.Contract) && Mapped(p)).Take(6))
                Add(owner, site);
        return evidence.Distinct().Take(12).ToArray();
    }
}
