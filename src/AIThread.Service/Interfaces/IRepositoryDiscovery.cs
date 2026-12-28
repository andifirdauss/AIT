using AIThread.Common.DTOs;
using AIThread.Service.Models;

namespace AIThread.Service.Interfaces;

public interface IRepositoryDiscovery
{
    void Schedule(Guid id);
    Task RunAsync(CancellationToken ct);
    Task<Guid[]> PendingAsync(CancellationToken ct);
    Task<DiscoveryReport> ReportAsync(Guid id, CancellationToken ct);
    Task<DiscoveryReport> ConfigureAsync(Guid id, DiscoveryConsent consent, CancellationToken ct);
    Task<DiscoveryReport> AnalyzeAsync(Guid id, DiscoveryAnalysisRequest request, CancellationToken ct);
    Task<DiscoveryReport> ConfirmAsync(Guid id, DiscoveryReview review, IProjectService projects, CancellationToken ct);
    Task<DiscoveryExcerpt> EvidenceAsync(Guid id, Guid sourceId, string name, string fingerprint, int index, CancellationToken ct);
    Task<ImpactScope?> ImpactScopeAsync(Guid id, CancellationToken ct);
    Task<DiscoveryReport> ChangeAsync(Guid id, DiscoveryAction request, IProjectService? projects, CancellationToken ct);
    Task<string> ContextAsync(Guid id, string key, string? query, IMemoryService memory, CancellationToken ct);
}
