using System.Text.Json;
using AIThread.Common.Entities;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class IntegrationAdvisor
{
    private async Task<Choice?> AskAsync(AiNode node, string data, List<Choice> choices, CancellationToken ct)
    {
        var reply = await caller.ChatAsync(node, current => Task.FromResult(new ChatCompletionRequest
        {
            Model = current.Model,
            Messages = [ChatMessages.System(Prompt), ChatMessages.User(data)],
            Temperature = 0,
            MaxTokens = Math.Min(512, current.MaxTokens)
        }), ct);
        if (reply.Result is not { ToolCalls.Count: 0, Content.Length: > 0 and <= 512 } ||
            reply.Result.FinishReason is "length" or "tool_calls" or "content_filter") return null;
        var result = JsonSerializer.Deserialize<Choice>(reply.Result.Content, Json);
        return result != null && choices.Contains(result) ? result : null;
    }
}
