using System.Text.Json.Nodes;
using AIThread.Common.Entities;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;

namespace AIThread.Tests;

public sealed partial class RepoMemoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeepScanChecksCitationsAgainstAbsoluteLinesBeyondFirstExcerpt(bool wrongOffset)
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        h.Project.Write("OrderService.cs", string.Concat(Enumerable.Repeat("// Order handling documentation\n", 350)) + "public class FinalApproval {}\n");
        await GitAsync(h, "add", "OrderService.cs");
        await GitAsync(h, "-c", "user.email=scan@example.invalid", "-c", "user.name=Scan", "-c", "commit.gpgsign=false", "commit", "-m", "Long file");
        var scan = Create(h, state, new TailModel(wrongOffset), new Clock());
        if (wrongOffset)
        {
            await Assert.ThrowsAsync<AppValidationException>(() => scan.DeepScanAsync(h.ProjectId, Ct));
            Assert.Null(Assert.Single(await scan.StatusesAsync(Ct)).ScannedCommit);
            return;
        }
        var finding = Assert.Single((await scan.DeepScanAsync(h.ProjectId, Ct)).Findings);
        Assert.Equal(351, finding.Line);
        Assert.Equal("OrderService.cs", finding.File);
    }

    private sealed class TailModel(bool wrongOffset) : IMemoryAi
    {
        public Task<AiNode?> PickNodeAsync(CancellationToken ct) => Task.FromResult<AiNode?>(null);
        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<(JsonNode? Json, int Tokens, string Model)> AskJsonAsync(string system, string input, int maxTokens, CancellationToken ct)
        {
            var files = JsonNode.Parse(input)!["Files"]!.AsArray();
            var part = files.Single(f => f!["Text"]!.GetValue<string>().Contains("FinalApproval"))!;
            Assert.True(part["FirstLine"]!.GetValue<int>() > 1);
            return Task.FromResult<(JsonNode?, int, string)>((JsonNode.Parse($$"""
                {"modules":[{"module":"Order","summary":"Approval","findings":[{"text":"Final approval class","file":{{part["File"]}},"line":{{(wrongOffset ? 1 : 351)}}}]}]}
                """), 50, "extractor"));
        }
    }
}
