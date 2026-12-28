using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public sealed record DiscoveryMatch(Guid? ProjectId, string Name, bool Identity, bool Team, bool Available,
    bool Partial, string[] Contracts, IntegrationSite[] Providers);
public sealed record DiscoveryInput(Guid SourceId, string SourceName, IntegrationHint Hint, DiscoveryMatch[] Candidates,
    bool Partial, bool Team, string Fingerprint, bool AllowMemory = true, string? SourceKey = null);

public interface IIntegrationAdvisor
{
    Task<IntegrationAdvice> AnalyzeAsync(DiscoveryInput input, string? note, CancellationToken ct);
}
