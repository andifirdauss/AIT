using System.Text.Json;
using AIThread.Common.Enums;
using AIThread.Service.CliBackend;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;

namespace AIThread.Tests;

public sealed class KnowledgeReviewerTests
{
    private const string Citation = "5:     public string? Name;";
    private static readonly KnowledgeReviewItem Item = new(Guid.Parse("144893a9-6a39-4c29-a129-c65cdb0ee4ac"),
        "Order", "Order declares a nullable Name field.", "Order.cs", 5, "4: class Order {\n" + Citation + "\n6: }", "extractor");
    private static readonly KnowledgeReviewItem Other = Item with
    {
        Id = Guid.Parse("5265d64b-4fec-4f23-ae07-6964408b13fa"), Text = "This is deployed to production.", ExtractorModel = "other-model"
    };
    private static readonly string Positive = JsonSerializer.Serialize(new { id = Item.Id, verified = true, citation = Citation });
    private static readonly string Negative = JsonSerializer.Serialize(new { id = Other.Id, verified = false, citation = "" });

    [Fact]
    public async Task Only_directly_supported_verdicts_from_an_independent_active_reviewer_are_returned()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await harness.AddNodeAsync(NodeRole.Reviewer, "inactive", priority: 1, isActive: false);
        await harness.AddNodeAsync(NodeRole.Reviewer, "EXTRACTOR", priority: 2);
        await harness.AddNodeAsync(NodeRole.Reviewer, Other.ExtractorModel, priority: 3);
        var node = await harness.AddNodeAsync(NodeRole.Reviewer, "reviewer");
        var slots = harness.Service<INodeConcurrencyLimiter>();
        harness.Router.On(ScriptedAgent.Other, call =>
        {
            Assert.True(CliSlots.IsBackground);
            Assert.Equal(node.MaxConcurrency - 1, slots.Available(node));
            Assert.Equal(node.Model, call.Model);
            using var payload = JsonDocument.Parse(call.LastUser);
            Assert.Equal(Item.Evidence, payload.RootElement[0].GetProperty("evidence").GetString());
            Assert.Equal(Other.Text, payload.RootElement[1].GetProperty("text").GetString());
            return ScriptedRouter.Text($"[{Negative},{Positive}]", 17);
        });

        var result = await harness.Service<IKnowledgeReviewer>().ReviewAsync([Item, Other], 500, default);

        Assert.Equal(Item.Id, Assert.Single(result.Verified));
        Assert.Equal(34, result.Tokens);
        Assert.Equal(node.MaxConcurrency, slots.Available(node));
    }

    [Fact]
    public async Task Missing_independence_or_ambiguous_evidence_never_sends_a_request()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var reviewer = harness.Service<IKnowledgeReviewer>();
        await harness.AddNodeAsync(NodeRole.Planner, "planner");
        await harness.AddNodeAsync(NodeRole.Reviewer, "cli:codex:");
        Assert.Empty((await reviewer.ReviewAsync([Item with { ExtractorModel = "CLI:codex" }], 500, default)).Verified);
        Assert.Empty((await reviewer.ReviewAsync([Item with { ExtractorModel = "unknown" }], 500, default)).Verified);
        Assert.Empty((await reviewer.ReviewAsync([Item with { Line = 1 }], 500, default)).Verified);
        Assert.Empty((await reviewer.ReviewAsync([Item with { Evidence = Item.Evidence + "\n5: wrong" }], 500, default)).Verified);
        Assert.Empty((await reviewer.ReviewAsync([Item, Item], 500, default)).Verified);
        Assert.Empty((await reviewer.ReviewAsync([Item], 0, default)).Verified);
        Assert.Empty(harness.Router.Calls);
    }

    [Fact]
    public async Task Unavailable_reviewer_does_not_fall_back_to_extractor()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var extractor = await harness.AddNodeAsync(NodeRole.Reviewer, Item.ExtractorModel);
        await harness.AddNodeAsync(NodeRole.Reviewer, "reviewer", fallbackNodeId: extractor.Id);
        harness.Router.On(ScriptedAgent.Other, _ => throw new NineRouterException(Item.Evidence, 429))
            .On(ScriptedAgent.Other, ScriptedRouter.Text($"[{Positive}]"));

        var result = await harness.Service<IKnowledgeReviewer>().ReviewAsync([Item], 500, default);

        Assert.Empty(result.Verified);
        Assert.Equal("reviewer", Assert.Single(harness.Router.Calls).Model);
    }

    [Fact]
    public async Task Invalid_or_partial_batch_never_verifies_any_item_and_still_accounts_for_usage()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await harness.AddNodeAsync(NodeRole.Reviewer, "reviewer");
        var reviewer = harness.Service<IKnowledgeReviewer>();
        var valid = $"[{Positive},{Negative}]";
        string[] invalid =
        [
            "approved", "not JSON " + valid, $"[{Positive}]", $"[{Positive},{Positive}]", $"[{Positive},null]",
            valid.Replace(Other.Id.ToString(), Guid.Empty.ToString()),
            valid.Replace("\"verified\":true", "\"verified\":\"true\""),
            valid.Replace("\"verified\":true", "\"verified\":false,\"verified\":true"),
            valid.Replace("\"verified\":false,", ""),
            valid.Replace("\"verified\":true", "\"verified\":true,\"unsupported\":true"),
            valid.Replace(Citation, "4: class Order {"), valid.Replace(Citation, "5: public string? Name;"),
            valid.Replace(Citation, "5:     public string? Address;"), valid.Replace(Citation, "")
        ];
        foreach (var content in invalid)
        {
            harness.Router.On(ScriptedAgent.Other, ScriptedRouter.Text(content));
            var result = await reviewer.ReviewAsync([Item, Other], 500, default);
            Assert.Empty(result.Verified);
            Assert.Equal(20, result.Tokens);
        }
        harness.Router.On(ScriptedAgent.Other, ScriptedRouter.Text(valid) with { FinishReason = "length" });
        Assert.Empty((await reviewer.ReviewAsync([Item, Other], 500, default)).Verified);
    }

    [Fact]
    public async Task Cancellation_discards_late_positive_reply_and_releases_slot()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var node = await harness.AddNodeAsync(NodeRole.Reviewer, "reviewer");
        using var cancellation = new CancellationTokenSource();
        harness.Router.On(ScriptedAgent.Other, _ =>
        {
            cancellation.Cancel();
            return ScriptedRouter.Text($"[{Positive}]");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.Service<IKnowledgeReviewer>()
            .ReviewAsync([Item], 500, cancellation.Token));
        Assert.Equal(node.MaxConcurrency, harness.Service<INodeConcurrencyLimiter>().Available(node));
    }
}
