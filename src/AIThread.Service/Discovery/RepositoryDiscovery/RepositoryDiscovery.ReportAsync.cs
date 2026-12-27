using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    public Task<DiscoveryReport> ReportAsync(Guid id, CancellationToken ct) => ChangeAsync(id, new("view", id, ""), null, ct);
}
