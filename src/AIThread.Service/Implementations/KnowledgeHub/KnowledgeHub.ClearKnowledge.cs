using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static HubEnableRequest ClearKnowledge(HubEnableRequest options) => options with
    {
        Cursor = false, Claude = false, Codex = false, Antigravity = false, CliKnowledge = null, Files = false
    };
}
