using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerAgent
{
    // Allowed: a waiting plan is accepted as it is (no model call), a waiting command runs and its output becomes the
    // paused call's result. "Always" also saves a grant per item. Denied (or answered with something else): the planner
    // hears so, with the developer's words, and goes on.
    public async Task<PlanningResult> ResumeApprovalAsync(
        PlannerInput input,
        PlannerConversation conversation,
        PlannerApproval approval,
        ApprovalDecision? decision,
        string reply,
        ThreadRecorder recorder,
        ClientProgress progress,
        CancellationToken cancellationToken)
    {
        if (decision is { } proposed && !approval.Request.Offers(proposed)) decision = ApprovalDecision.Deny;
        if (approval.DatabaseChange is { } pending && decision is ApprovalDecision.Always &&
            input.Databases?.Any(d => d.Id == pending.DatabaseId && d.AllowWrites && !d.IsProd) != true)
            decision = ApprovalDecision.Deny;
        var allowed = decision is ApprovalDecision.Once or ApprovalDecision.Always or ApprovalDecision.AlwaysPattern or ApprovalDecision.AlwaysAll;
        // "Always allow the pattern" keeps the pattern of a command item ("npm install *"), "allow all commands" the grant
        // "*" for a command item; the other items get a plain grant.
        if (decision is ApprovalDecision.AlwaysAll && approval.Request.AllowAll)
        {
            foreach (var item in approval.Request.Items)
                if (item.Kind == ApprovalKind.Command || ApprovalTargets.CanSave(item.Kind, item.Target))
                    await approvals.GrantAsync(input.Project.ProjectId, item.Kind,
                        item.Kind == ApprovalKind.Command ? ApprovalTargets.AllCommands : item.Target, recorder.Thread.Id, cancellationToken);
        }
        else if (decision is ApprovalDecision.Always or ApprovalDecision.AlwaysPattern && approval.Request.AllowAlways)
            foreach (var item in approval.Request.Items)
                await approvals.GrantAsync(input.Project.ProjectId, item.Kind,
                    decision == ApprovalDecision.AlwaysPattern && item.Pattern is { } pattern ? pattern : item.Target, recorder.Thread.Id, cancellationToken);

        var how = decision switch
        {
            ApprovalDecision.Always => Lang.T("selalu", "always"),
            ApprovalDecision.AlwaysPattern => Lang.T("selalu, pola", "always, pattern"),
            ApprovalDecision.AlwaysAll => Lang.T("selalu, semua perintah", "always, all commands"),
            _ => Lang.T("sekali", "once")
        };
        if (decision is ApprovalDecision.Rehearse)
            recorder.Log(ActivityLevel.Info, Lang.T($"Developer memilih latihan lokal dulu: {Targets(approval)}", $"The developer chose a local rehearsal first: {Targets(approval)}"));
        else
            recorder.Log(allowed ? ActivityLevel.Info : ActivityLevel.Warning, allowed
                ? Lang.T($"Developer mengizinkan ({how}): {Targets(approval)}", $"The developer allowed ({how}): {Targets(approval)}")
                : Lang.T($"Developer menolak: {Targets(approval)}", $"The developer denied: {Targets(approval)}"));

        if (allowed && approval.Plan is { } plan)
        {
            recorder.Workflow.Bind(input.Project, input.Scope, input.Request, secrets);
            var node = input.Nodes.FirstOrDefault(n => n.Id == conversation.NodeId) ?? input.Nodes[0];
            return new PlanningResult(plan, conversation.Step, conversation.Tokens, conversation.CachedTokens, node, ToolsNodeTokens: conversation.ToolsNodeTokens);
        }

        var instruction = decision is null && !string.IsNullOrWhiteSpace(reply) ? $"\nThe developer replied instead (it may change the request):\n{reply.Trim()}" : string.Empty;
        string toolResult;
        if (approval.DatabaseChange is { } change)
            toolResult = decision is ApprovalDecision.Rehearse && approval.Request.AllowRehearse
                ? await runner.RehearseDatabaseChangeAsync(change, input, recorder, progress, cancellationToken)
                : allowed
                    ? await runner.RunApprovedDatabaseChangeAsync(change, input, recorder, progress, cancellationToken)
                    : $"Error: the developer did not allow changing {change.DatabaseName}. Nothing was run (the backup {change.BackupId.ToString("N")[..8]} was kept). Do without it, or give the statement in the summary for the developer to run.{instruction}";
        else if (allowed && approval.Command is { } command)
            toolResult = await runner.RunApprovedCommandAsync(command, input, recorder, progress, cancellationToken);
        else if (allowed && approval.Fetch is { } fetch)
            toolResult = await runner.RunApprovedFetchAsync(fetch, input, recorder, progress, cancellationToken);
        else if (approval.Fetch is not null)
            toolResult = $"Error: the developer did not allow fetching {Targets(approval)}. Do without it, or name the page in the summary for the developer to check.{instruction}";
        else if (approval.Plan is not null)
            toolResult = $"Plan rejected: the developer did not allow changing files outside the project root ({Targets(approval)}). Plan within the project root, or put the outside change in \"answer\" for the developer to make.{instruction}";
        else
            toolResult = $"Error: the developer did not allow this command. Do without it, or name in the summary what the developer should run themselves.{instruction}";

        return await ResumeAsync(input, conversation, toolResult, recorder, progress, cancellationToken);
    }
}
