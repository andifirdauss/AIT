using System.Text.Json.Nodes;
using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public interface IPromptTrace
{
    PromptTraceDto Get(Guid nodeId);

    PromptTraceDto Set(Guid nodeId, bool enabled);

    void Clear(Guid nodeId);

    void Record(Guid nodeId, Guid threadId, string model, int attempt, JsonArray messages, JsonArray? tools);
}
