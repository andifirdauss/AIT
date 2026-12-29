using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public HubClientStatusDto[] GetClients() => ClientStatuses(GetPolicy());
}
