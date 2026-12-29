using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public async Task<HubSettingsDto> GetSettingsAsync(CancellationToken ct)
    {
        var policy = GetPolicy();
        var legacyEnabled = false;
        if (policy.Revision == Guid.Empty)
            await EnabledProjectsAsync((_, _) => legacyEnabled = true, ct);
        return new HubSettingsDto(policy.Enabled, policy.Options, legacyEnabled);
    }
}
