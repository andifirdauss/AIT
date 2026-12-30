using System.Diagnostics;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService
{
    private const int MaxCompareCases = 3;
    private const int MaxCompareChars = 4000;

    public async Task<PromptComparisonDto> CompareAsync(Guid nodeId, ComparePromptRevisionsRequest request, CancellationToken cancellationToken)
    {
        if (!request.Consent)
            throw new AppValidationException(Lang.T("Setujui pengiriman input sintetis ke model dan kemungkinan biaya terlebih dahulu.",
                "First consent to sending the synthetic input to the model and possible charges."));
        if (request.Cases is not { Count: > 0 and <= MaxCompareCases })
            throw new AppValidationException(Lang.T($"Pilih 1 hingga {MaxCompareCases} kasus.",
                $"Choose 1 to {MaxCompareCases} cases."));
        if (request.Cases.Any(c => string.IsNullOrWhiteSpace(c.Input) || c.Input.Length > MaxCompareChars || c.Expected is null))
            throw new AppValidationException(Lang.T("Setiap kasus memerlukan input dan teks yang diharapkan.",
                "Every case needs an input and the expected text."));

        var node = await NodeAsync(nodeId, cancellationToken);
        if (node.Model.StartsWith("cli:", StringComparison.OrdinalIgnoreCase))
            throw new AppValidationException(Lang.T("Perbandingan tidak tersedia untuk model berbasis CLI.",
                "Comparison is unavailable for CLI-backed models."));

        var entry = Snapshot(nodeId);
        var arms = new[] { request.RevisionA, request.RevisionB }
            .Select(id => (Revision: id, Instructions: Instructions(node, entry, id)))
            .ToArray();

        await _comparison.WaitAsync(cancellationToken);
        try
        {
            var results = new List<PromptComparisonArmDto>(arms.Length);
            foreach (var arm in arms)
                results.Add(new(arm.Revision, await RunArmAsync(node, AgentPrompts.RolePrompt(node.Role) + AgentPrompts.TrustBoundary + AgentPrompts.NodeInstructions(arm.Instructions), request.Cases, cancellationToken)));
            return new(node.Model, results);
        }
        finally { _comparison.Release(); }
    }

    private async Task<IReadOnlyList<PromptComparisonRunDto>> RunArmAsync(AiNode node, string systemPrompt,
        IReadOnlyList<PromptComparisonCase> cases, CancellationToken cancellationToken)
    {
        var runs = new List<PromptComparisonRunDto>(cases.Count);
        for (var index = 0; index < cases.Count; index++)
        {
            var sample = cases[index];
            var elapsed = new Stopwatch();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                using var slot = await limiter.AcquireAsync(node, timeout.Token);
                elapsed.Start();
                var reply = await router.ChatAsync(new ChatCompletionRequest
                {
                    Model = node.Model,
                    Messages = [ChatMessages.System(systemPrompt), ChatMessages.User(sample.Input)],
                    Temperature = node.Temperature,
                    IsolatedComparison = true
                }, cancellationToken: timeout.Token);
                elapsed.Stop();
                var output = Mask(reply.Content.Trim());
                runs.Add(new(index + 1, string.Equals(output, sample.Expected.Trim(), StringComparison.Ordinal),
                    output, null, reply.PromptTokens, reply.CompletionTokens, elapsed.ElapsedMilliseconds));
            }
            catch (Exception ex) when (ex is NineRouterException or HttpRequestException or IOException or TimeoutException or OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                elapsed.Stop();
                runs.Add(new(index + 1, false, null, Mask(ex.Message), null, null, elapsed.ElapsedMilliseconds));
            }
        }
        return runs;
    }
}
