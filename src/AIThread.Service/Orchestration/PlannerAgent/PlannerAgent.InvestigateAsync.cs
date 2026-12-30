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
        string? badge,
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
            await PlannerToolRunner.AnnounceAsync(tool, parameters, "Planner (local lookup)", string.Empty, recorder, progress, cancellationToken, badge);
            var local = await runner.RunAsync(tool, parameters, input with { CanApprove = false }, tools, run.MemoriesRead, string.Empty, recorder, progress, cancellationToken);
            return local with { Output = PlannerToolRunner.Limit(local.Output, 8_000) };
        }
        var group = holder ?? (run.Groups.Count == 1 ? run.Groups[0] : run.Groups.FirstOrDefault(g => string.Equals(g.Key, agent, StringComparison.OrdinalIgnoreCase)));
        if (group is null)
            return new PlannerToolOutcome($"Error: \"agent\" must be one of: {string.Join(", ", run.Groups.Select(g => g.Key))}.", null, true);

        var label = $"#{Interlocked.Increment(ref run.Investigations)}";
        var nodePrefix = $"{label} › ";
        var detail = $"{label} {(run.Groups.Count > 1 ? $"[{group.Key}] " : string.Empty)}{Diagnostics.DiagnosticText.Mask(PlannerToolRunner.Describe(PlannerTools.Investigate, args))}";
        recorder.PlannerActivity(PlannerTools.Investigate, detail);
        recorder.Log(ActivityLevel.Debug, $"Planner → investigate {label} ({group.Node.Name}): {question}");
        progress.ToolCalled();
        if (progress.Detailed)
            await progress.StepAsync(PlannerToolRunner.Lead(string.Empty, PlannerTools.Investigate) + ClientProgress.BadgeSlot(badge) + detail, cancellationToken, hang: PlannerToolRunner.LeadColumn + ClientProgress.SlotWidth);

        try
        {
            var result = await toolsNodeAgent.InvestigateAsync(group, question, input, tools, run.MemoriesRead, label, recorder, progress, cancellationToken);
            Interlocked.Add(ref run.ToolsNodeTokens, result.Tokens);
            recorder.Investigation.Finding(question, result.Findings);
            if (!progress.Detailed) return new PlannerToolOutcome(result.Findings, null);
            // The wait for a tools node slot shows only when there was one: MaxConcurrency too low for the parallel calls.
            var queued = result.QueueTime.TotalMilliseconds >= 100 ? Lang.T($", antre {FinalReport.Duration(result.QueueTime)}", $", queued {FinalReport.Duration(result.QueueTime)}") : string.Empty;
            await progress.StepAsync(nodePrefix + ClientProgress.Pad("complete", PlannerTools.NameColumn) + Lang.T($"{result.Steps} langkah · {FinalReport.Duration(result.Elapsed)} (model {FinalReport.Duration(result.ModelTime)}, laporan {FinalReport.Duration(result.ReportTime)}{queued}) · {FinalReport.Tokens(result.Tokens)} token{(result.CachedTokens > 0 ? $" · c{FinalReport.Tokens(result.CachedTokens)}" : string.Empty)} · {result.Node.Model}", $"{result.Steps} steps · {FinalReport.Duration(result.Elapsed)} (model {FinalReport.Duration(result.ModelTime)}, report {FinalReport.Duration(result.ReportTime)}{queued}) · {FinalReport.Tokens(result.Tokens)} tokens{(result.CachedTokens > 0 ? $" · c{FinalReport.Tokens(result.CachedTokens)}" : string.Empty)} · {result.Node.Model}"), cancellationToken, hang: PlannerToolRunner.Hang(nodePrefix));
            return new PlannerToolOutcome(result.Findings, null);
        }
        catch (NineRouterException ex) when (!cancellationToken.IsCancellationRequested)
        {
            recorder.Log(ActivityLevel.Warning, Lang.T($"Tools node '{group.Node.Name}' gagal menjawab investigasi {label}: {ex.Message}", $"Tools node '{group.Node.Name}' failed to answer investigation {label}: {ex.Message}"));
            await progress.StepAsync(nodePrefix + ClientProgress.Pad("failed", PlannerTools.NameColumn) + Lang.T($"tools node {group.Node.Model} gagal: {ex.Message}", $"tools node {group.Node.Model} failed: {ex.Message}"), cancellationToken, hang: PlannerToolRunner.Hang(nodePrefix));
            return new PlannerToolOutcome($"Error: the sub agent is unavailable ({ex.Message}). Try again later or plan with what you already know.", null, true);
        }
    }
}
