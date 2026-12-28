using System.Data.Common;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class IntegrationAdvisor
{
    public async Task<IntegrationAdvice> AnalyzeAsync(DiscoveryInput input, string? note, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var choices = Choices(input);
        try
        {
            var node = (await nodes.GetActiveAsync(NodeRole.ToolsNode, ct)).FirstOrDefault()
                ?? (await nodes.GetActiveAsync(NodeRole.Planner, ct)).FirstOrDefault();
            if (node is not null)
            {
                var data = await ObservationsAsync(input, choices, note, ct);
                var choice = await AskAsync(node, data, choices, ct);
                // A second opinion is for a genuine tie, not a retry for malformed or failed replies.
                if (node.Role == NodeRole.ToolsNode && choice?.Reason == "ambiguous" && choices.Count > 1 &&
                    (await nodes.GetActiveAsync(NodeRole.Planner, ct)).FirstOrDefault() is { } planner)
                {
                    node = planner;
                    choice = await AskAsync(node, data, choices, ct);
                }
                ct.ThrowIfCancellationRequested();
                if (choice != null) return Advice(input, choice, node.Role == NodeRole.ToolsNode ? "tools" : "planner");
            }
        }
        catch (Exception error) when (error is NineRouterException or HttpRequestException or IOException or DbException or
            InvalidOperationException or TimeoutException or OperationCanceledException or JsonException or AppValidationException)
        {
            // No provider messages, credentials or partial model replies in the persisted report.
        }
        ct.ThrowIfCancellationRequested();
        return Advice(input, choices[0], "local");
    }
}
