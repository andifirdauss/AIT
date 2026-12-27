using System.Data.Common;
using System.Text.Json;
using AIThread.Common.Enums;
using AIThread.Service.CliBackend;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeReviewer
{
    public async Task<KnowledgeReviewResult> ReviewAsync(IReadOnlyList<KnowledgeReviewItem> items, int maxTokens,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (items.Count == 0 || maxTokens <= 0) return Pending;

        var citations = new Dictionary<Guid, string>(items.Count);
        var extractors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Module) || string.IsNullOrWhiteSpace(item.Text)
                || string.IsNullOrWhiteSpace(item.File) || ModelId(item.ExtractorModel) is not { } model
                || Citation(item) is not { } citation || !citations.TryAdd(item.Id, citation))
                return Pending;
            extractors.Add(model);
        }

        var tokens = 0;
        try
        {
            var reviewers = await nodes.GetActiveAsync(NodeRole.Reviewer, cancellationToken);
            var reviewer = reviewers.FirstOrDefault(n => n.MaxTokens > 0 && ModelId(n.Model) is { } id
                && !extractors.Contains(id) && !health.IsBlocked(n.Model));
            if (reviewer is null) return Pending;

            // Never follow a node fallback: it can be inactive or run the same model as the extractor.
            using var background = CliSlots.Background();
            using var lease = await slots.AcquireAsync(reviewer, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var input = JsonSerializer.Serialize(items.Select(i => new { i.Id, i.Module, i.Text, i.File, i.Line, i.Evidence }), Json);
            var reply = await router.ChatAsync(new ChatCompletionRequest
            {
                Model = reviewer.Model,
                Messages = [ChatMessages.System(Instructions), ChatMessages.User(input)],
                MaxTokens = Math.Min(maxTokens, reviewer.MaxTokens),
                Temperature = 0
            }, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            tokens = reply.TotalTokens;
            if (reply.FinishReason == "stop" && reply.ToolCalls.Count == 0 && !string.IsNullOrWhiteSpace(reply.Content))
            {
                var verified = Verified(reply.Content, citations);
                cancellationToken.ThrowIfCancellationRequested();
                return new(verified, tokens);
            }
        }
        catch (Exception error) when (error is NineRouterException or JsonException or DbException or HttpRequestException
                                      or IOException or TimeoutException or OperationCanceledException)
        {
            // Provider errors may echo evidence. Leave the batch pending without recording the payload or error.
            cancellationToken.ThrowIfCancellationRequested();
        }
        return tokens == 0 ? Pending : Pending with { Tokens = tokens };
    }
}
