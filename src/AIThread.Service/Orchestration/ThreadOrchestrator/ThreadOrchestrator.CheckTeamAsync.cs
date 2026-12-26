using System.Diagnostics;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private async Task<ThreadResult?> CheckTeamAsync(PreparedThread prepared, PlannerInput input, PlanningResult planning,
        ThreadRecorder recorder, ClientProgress progress, Stopwatch planClock, Stopwatch total, CancellationToken token)
    {
        var plan = planning.Plan!;
        var stream = input.Stream!;
        var remaining = plan.Tasks.Where(t => !stream.Sent(t)).ToList();
        var active = recorder.Team!;
        var pending = prepared.Resume?.Question.Approval;
        var previous = pending?.Team;
        var choice = previous is null ? null : TeamOverlap.Parse(prepared.Reply);
        if (previous is not null && (previous.ProjectKey != input.Project.Key || choice == ApprovalDecision.Deny))
        {
            await stream.DrainAsync();
            var stopped = Lang.T("Sisa rencana tidak dijalankan. Tugas yang sudah selesai tetap tersimpan.",
                "The remaining plan was not executed. Completed tasks are preserved.");
            await FinishAsync(recorder, ThreadStatus.Cancelled, stopped, total, 0, null, stopped);
            await progress.FinalAsync(stopped, token);
            return new ThreadResult(recorder.Thread.Id, ThreadStatus.Cancelled, progress.Transcript, TotalTokens(recorder.Thread));
        }

        // Ordinary noninteractive calls still get a visible warning. The dashboard can answer through its thread page.
        var conflicts = await team.AnnounceAsync(active, remaining, token);
        if (active.Warned && previous is not null && choice != ApprovalDecision.Once) conflicts = previous.Conflicts;
        if (previous is null && conflicts.Count == 0) return null;
        if (choice == ApprovalDecision.Once && conflicts.All(previous!.Covers)) return null;
        if (choice == ApprovalDecision.WaitForTeam)
        {
            await progress.StepAsync(Lang.T("Menunggu pekerjaan tim selesai", "Waiting for team work to finish"), token);
            for (var i = 0; i < 24 && conflicts.Count > 0 && !active.Warned; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                conflicts = await team.AnnounceAsync(active, remaining, token);
            }
            if (conflicts.Count == 0 && !active.Warned) return null;
        }
        if (choice == ApprovalDecision.SeparateBranch && !active.Warned && pending!.Request.SeparateBranch is { } branch && conflicts.All(previous!.Covers))
        {
            if (await CanBranchAsync(input, recorder, token) && (await GitProcess.RunAsync(input.Project.RootPath, ["switch", "-c", branch], token)).Ok)
            {
                await recorder.UpdateThreadAsync(t => t.GitBranch = branch);
                recorder.Log(ActivityLevel.Info, Lang.T($"Branch baru dipilih: {branch}.", $"Switched to new branch: {branch}."));
                await team.AnnounceAsync(active, remaining, token);
                return null;
            }
            await progress.StepAsync(Lang.T("Branch baru tidak dapat dibuat. Periksa HEAD dan perubahan lokal.",
                "Could not create a branch. Check HEAD and local changes."), token);
        }
        // "Independent" is not consent for formerly conflicting tasks, even if the other thread just ended.
        if (choice == ApprovalDecision.Independent && previous is not null)
            conflicts = conflicts.Concat(previous.Conflicts).DistinctBy(c => (c.Other.ThreadId, c.File)).ToList();
        if (conflicts.Count == 0 && previous is not null) conflicts = previous.Conflicts;
        var independent = TeamOverlap.Independent(input.Scope, remaining, conflicts);
        if (choice == ApprovalDecision.Independent && pending!.Request.AllowIndependent && independent.Count > 0 && !active.Warned)
        {
            input.Scope.AllowWrites(plan.OutsideFolders ?? []);
            await progress.StepAsync(Lang.T($"Menjalankan {independent.Count} tugas tanpa benturan dulu.",
                $"Running {independent.Count} independent task(s) first."), token);
            await recorder.UpdateThreadAsync(t => t.Status = ThreadStatus.Executing);
            await stream.RunIndependentAsync(plan, independent, token);
            await recorder.UpdateThreadAsync(t => t.PlanJson = plan.ToJson());
            independent.Clear();
        }

        var warning = Lang.T("Ada pekerjaan tim pada berkas yang sama. Ini peringatan, bukan kunci. Melanjutkan dapat menimbulkan konflik.",
            "Team work overlaps these files. This is a warning, not a lock. Continuing may cause conflicts.");
        if (stream.Executed > 0) warning += Lang.T($" {stream.Executed} tugas sudah dikirim, tidak diulang saat lanjut.",
            $" {stream.Executed} task(s) already dispatched will not run again on resume.");
        var items = conflicts.Select(c => new ApprovalItem(ApprovalKind.TeamOverlap, c.File,
            $"{c.Other.Developer} · {c.Other.Branch ?? "–"} · {c.Other.ThreadId.ToString("N")[..8]} {c.Symbol}".TrimEnd())).ToList();
        recorder.Log(ActivityLevel.Warning, warning + " " + string.Join("; ", items.Select(i => i.Target + " · " + i.Detail)));
        if (!input.CanApprove)
        {
            await progress.StepAsync(warning, token);
            foreach (var item in items) await progress.DetailAsync($"{item.Target}: {item.Detail}", token);
            return null;
        }
        await stream.DrainAsync();
        StopBackgroundProcesses(recorder);
        if (active.Warned) warning += Lang.T(" Status tim tidak bisa dikonfirmasi ulang.", " Team status could not be reconfirmed.");
        var permission = new ApprovalRequest(items, warning, AllowAlways: false)
        {
            AllowIndependent = independent.Count > 0 && !active.Warned,
            SeparateBranch = plan.Publish is null && stream.Executed == 0 && await CanBranchAsync(input, recorder, token)
                ? $"ait/team-{recorder.Thread.Id.ToString("N")[..12]}" : null
        };
        var approval = new PlannerApproval(permission, Plan: plan) { Team = new(input.Project.Key, conflicts) };
        var conversation = new PlannerConversation([], planning.Node.Id, planning.Steps, planning.Tokens, planning.CachedTokens,
            string.Empty, 0, false, planning.ToolsNodeTokens, Committed: stream.HasCommitted ? stream.Snapshot() : null);
        var pause = new PlannerPause(PlannerQuestion.ForApproval(approval), conversation);
        return await AwaitAnswerAsync(recorder, progress, input.Project, input.Request, planning, pause, input.UnitTests, planClock, total, token);
    }
}
