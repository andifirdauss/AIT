using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerAgent
{
    // The tools node's tool calls appear under "#n" lines, since investigations run in parallel.
    private async Task<PlannerToolOutcome> InvestigateAsync(
        JsonObject args,
        PlannerInput input,
        PlannerRun run,
        WorkspaceTools tools,
        ThreadRecorder recorder,
        ClientProgress progress,
        CancellationToken cancellationToken)
    {
        if (run.Groups.Count == 0) return new PlannerToolOutcome("Error: there are no sub agents.", null, true);
        var question = PlannerToolRunner.Str(args, "question");
        if (question is null) return new PlannerToolOutcome("Error: \"question\" is required.", null, true);
        var agent = PlannerToolRunner.Str(args, "agent");
        var lookup = args["lookup"] as JsonObject;
        var tool = lookup is null ? null : PlannerToolRunner.Str(lookup, "tool");
        var holder = tool is null ? null : run.Groups.FirstOrDefault(g =>
            (agent is null || string.Equals(g.Key, agent, StringComparison.OrdinalIgnoreCase)) && g.Tools.Contains(tool));
        if (holder is not null && tool is not null && lookup?["args"] is JsonObject parameters
            && WorkflowPaths.LocalReadFits(tool, PlannerToolRunner.Int(parameters, "startLine"), PlannerToolRunner.Int(parameters, "endLine"),
                PlannerToolRunner.Bool(parameters, "wide") || tool == PlannerTools.SearchText && string.IsNullOrWhiteSpace(PlannerToolRunner.Str(parameters, "path")),
                PlannerToolRunner.Bool(parameters, "regex")) && Interlocked.Increment(ref run.LocalLookups) <= 8)
        {
            PlannerToolRunner.Announce(tool, parameters, "Planner (local lookup)", string.Empty, recorder);
            var local = await runner.RunAsync(tool, parameters, input with { CanApprove = false }, tools, run.MemoriesRead, string.Empty, recorder, progress, cancellationToken);
            return local with { Output = PlannerToolRunner.Limit(local.Output, 8_000) };
        }
        var group = holder ?? (run.Groups.Count == 1 ? run.Groups[0] : run.Groups.FirstOrDefault(g => string.Equals(g.Key, agent, StringComparison.OrdinalIgnoreCase)));
        if (group is null)
            return new PlannerToolOutcome($"Error: \"agent\" must be one of: {string.Join(", ", run.Groups.Select(g => g.Key))}.", null, true);

        var label = $"#{Interlocked.Increment(ref run.Investigations)}";
        var detail = $"{label} {(run.Groups.Count > 1 ? $"[{group.Key}] " : string.Empty)}{Diagnostics.DiagnosticText.Mask(PlannerToolRunner.Describe(PlannerTools.Investigate, args))}";
        recorder.PlannerActivity(PlannerTools.Investigate, detail);
        recorder.Log(ActivityLevel.Debug, $"Planner → investigate {label} ({group.Node.Name}): {question}");
        recorder.PlannerActivity(Lang.T("Menelusuri kode", "Exploring the code"));

        try
        {
            var result = await toolsNodeAgent.InvestigateAsync(group, question, input, tools, run.MemoriesRead, label, recorder, progress, cancellationToken);
            Interlocked.Add(ref run.ToolsNodeTokens, result.Tokens);
            recorder.Investigation.Finding(question, result.Findings);
            return new PlannerToolOutcome(result.Findings, null);
        }
        catch (NineRouterException ex) when (!cancellationToken.IsCancellationRequested)
        {
            recorder.Log(ActivityLevel.Warning, Lang.T($"Tools node '{group.Node.Name}' gagal menjawab investigasi {label}: {ex.Message}", $"Tools node '{group.Node.Name}' failed to answer investigation {label}: {ex.Message}"));
            return new PlannerToolOutcome($"Error: the sub agent is unavailable ({ex.Message}). Try again later or plan with what you already know.", null, true);
        }
    }
}
