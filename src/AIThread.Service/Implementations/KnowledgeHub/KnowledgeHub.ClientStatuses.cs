using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static HubClientStatusDto[] ClientStatuses(Policy policy) => HubClients.All.Select(client => new HubClientStatusDto(
        client.Id, client.Name, client.FullCliId, policy.Enabled && HasKnowledge(policy.Options, client.Id),
        policy.DatabaseClients?.Contains(client.Id) == true)).ToArray();
}
