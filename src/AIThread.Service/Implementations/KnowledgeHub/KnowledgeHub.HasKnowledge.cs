using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static bool HasKnowledge(HubEnableRequest options, string client) => client switch
    {
        "cursor" => options.Cursor,
        "claude" => options.Claude,
        "codex" => options.Codex,
        "antigravity" => options.Antigravity,
        _ => options.CliKnowledge?.Contains(client) == true
    };
}
