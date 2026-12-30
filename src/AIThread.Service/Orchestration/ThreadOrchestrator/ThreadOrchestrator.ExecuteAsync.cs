using System.Diagnostics;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private async Task<ThreadResult> ExecuteAsync(PreparedThread prepared, IThreadObserver observer, CancellationToken externalToken)
    {
        var thread = prepared.Thread;
        var request = prepared.Request;
        var total = Stopwatch.StartNew();
        using var benchmark = new ThreadBenchmark(total, thread.BenchmarkJson);
        using var cancellation = registry.Register(thread.Id, externalToken, benchmark.TokenUsage);
        var cancellationToken = cancellation.Token;
        var recorder = new ThreadRecorder(dbFactory, eventBus, activityLog, thread);
        // The secrets masked on the way to the models of this thread, for the footer.
        using var secretTally = secrets.BeginTally();

        RuntimeSettings settings;
        try
        {
            settings = await settingService.GetRuntimeAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            registry.Complete(thread.Id);
            return await FailAsync(recorder, new ClientProgress(observer, true), total, Lang.T($"Pengaturan tidak dapat dibaca: {ex.Message}", $"Settings cannot be read: {ex.Message}"));
        }

        var progress = new ClientProgress(observer, settings);
        return await GuardAsync(recorder, progress, total, request, keepContext: true, async () =>
        {
            var project = prepared.Project;
            await progress.AnchorAsync(ThreadAnchor.Line(project.Name, thread.Id), cancellationToken);

            var scope = new WorkspaceScope(project.RootPath, ProjectLocator.IgnoredDirectoriesFor(project.Stacks));
            if (prepared.Resume is null && ImpactRequest.Only(request.Prompt))
                return await ImpactOnlyAsync(request, project, settings, scope, recorder, progress, total, cancellationToken);

            await using var session = team.Start(project, scope, recorder, settings.EffectiveDeveloperName);
            recorder.Team = session;
            // The first active planner plans; its fallback chain takes over when it is rate limited or down.
            var planners = await nodeService.GetActiveAsync(NodeRole.Planner, cancellationToken);
            var planner = planners.FirstOrDefault()
                          ?? throw new OrchestrationException(Lang.T("Belum ada node Planner aktif. Tambahkan di menu Node.", "No active Planner node yet. Add one in the Node menu."));
            var executors = await nodeService.GetActiveAsync(NodeRole.Executor, cancellationToken);
            var wrapper = (await nodeService.GetActiveAsync(NodeRole.Wrapper, cancellationToken)).FirstOrDefault();
            var tester = await AutoTesterAsync(planner, recorder, cancellationToken);
            if (prepared.Resume is null) benchmark.Configure(planner, executors, wrapper, tester, settings);

            // 0. The project's unit tests: missing ones come back, and the related ones run while the planner plans.
            var resumedTests = prepared.Resume?.Conversation.UnitTests;
            if (prepared.Resume is { } continuation) recorder.Lessons = continuation.Conversation.Lessons;
            var resolvingTeam = prepared.Resume?.Question.Approval?.Team is not null;
            var earlier = prepared.Resume?.Conversation.Committed;
            var unitTests = resolvingTeam ? resumedTests : resumedTests ?? await unitTestStage.OpenAsync(project, settings, cancellationToken);
            // Every write is journaled, including tasks that run while the planner plans.
            var journal = new FileJournal(dbFactory, thread.Id, scope, artifacts) { Workflow = recorder.Workflow };
            if (unitTests is not null) unitTests.AttachJournal(journal, earlier is { Executed: true } && resumedTests is null);
            var (codeMap, labelsFromSession, promptFiles, previousTurn) = resolvingTeam
                ? (Array.Empty<Memory.CodeMapHit>(), null, Array.Empty<string>(), null)
                : await PromptCodeMapAsync(project, request, thread.Id, cancellationToken);
            var context = new PlannerInput(request, project, planners, scope, settings, CodeMap: codeMap, LabelsFromSession: labelsFromSession,
                Files: promptFiles, UnitTests: unitTests);
            if (prepared.Resume is null && ImpactAnalysis.Needed(context))
            {
                var report = await ImpactReportAsync(context, cancellationToken);
                recorder.Log(ActivityLevel.Info, report);
                await progress.PhaseAsync("·", Lang.T("Analisis dampak", "Impact analysis"), cancellationToken);
                await progress.TextAsync(report, cancellationToken);
                context = context with { Impact = report };
            }
            var sessionChanges = resolvingTeam ? null : await SessionChangesAsync(project, request.Session, thread.Id, cancellationToken);
            // What the working tree holds that no AIT thread wrote (another CLI, an IDE): memory does not know it yet.
            var outsideChanges = resolvingTeam ? null : await gitChanges.OutsideChangesAsync(project.ProjectId, cancellationToken);
            // Without a test project there is nothing to restore into or to run before the change.
            if (!resolvingTeam && resumedTests is null && unitTests is { Suites.Count: > 0, BaselineClosed: false })
            {
                await RestoreUnitTestsAsync(unitTests, executors, scope, settings, recorder, progress, cancellationToken);
                unitTestStage.StartBaseline(unitTests, promptFiles.Concat(codeMap.Select(h => h.Path)).ToList(), codeMap.Select(h => h.Module).Distinct().ToList(),
                    recorder, cancellationToken);
            }

            // The batches the planner commits before its final plan (commit_tasks); a resumed planner goes on with its own.
            var stream = new PlanStream(executionEngine, recorder, progress, executors, scope, settings, journal, settings.EarlyExecution, BaselineAsync, cancellationToken,
                earlier, earlier is { Executed: true } ? await EarlierResultsAsync(thread.Id, cancellationToken) : null);

            // The unit test baseline of a part of the plan, before its files change.
            async Task BaselineAsync(ThreadPlan part, CancellationToken token)
            {
                if (unitTests is null) return;
                var partFiles = part.Tasks.SelectMany(t => t.To is null ? [t.File] : new[] { t.File, t.To }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var partModules = (await codeMapper.MapQuicklyAsync(project, partFiles, token)).Select(h => h.Module)
                    .Concat(codeMap.Select(h => h.Module)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                await unitTestStage.CompleteBaselineAsync(unitTests, part, partModules, recorder, progress, token);
            }

            // 1. Plan
            await recorder.UpdateThreadAsync(t =>
            {
                t.Status = ThreadStatus.Planning;
                t.PlannerModel = planner.Model;
            });
            // Only an interactive workspace can answer a dashboard question; ordinary dashboard runs stay unattended.
            var canAsk = settings.PlannerCanAsk && !string.IsNullOrEmpty(request.SessionId)
                && (request.Source != ThreadSource.Dashboard || request.InteractiveWorkspace);
            // Permission can always be asked of a session, and of a dashboard thread through its page.
            var canApprove = !string.IsNullOrEmpty(request.SessionId) || request.Source == ThreadSource.Dashboard;
            var plannerInput = context with
            {
                CanAsk = canAsk, AutoTesting = tester is not null, PreviousTurn = previousTurn, SessionChanges = sessionChanges,
                CanApprove = canApprove, Databases = resolvingTeam ? null : await DatabasesAsync(project.ProjectId, cancellationToken), OutsideChanges = outsideChanges, Stream = stream
            };
            recorder.Workflow.SetPath(WorkflowPaths.ForRequest(plannerInput));
            var planClock = Stopwatch.StartNew();
            PlanningResult planning;
            await progress.PhaseAsync("🧠", $"Planner · {planner.Model}", cancellationToken);
            try
            {
                if (prepared.Resume is { Question.Approval: { Team: not null, Plan: { } pendingPlan } } overlap)
                {
                    // The plan was validated and authorized before the team check; do not send a choice back to the model.
                    planning = new PlanningResult(pendingPlan, overlap.Conversation.Step, overlap.Conversation.Tokens,
                        overlap.Conversation.CachedTokens, planners.FirstOrDefault(n => n.Id == overlap.Conversation.NodeId) ?? planner,
                        ToolsNodeTokens: overlap.Conversation.ToolsNodeTokens, MemoriesUsed: overlap.Conversation.Lessons.Count);
                }
                else if (prepared.Resume is { Question.Approval: { } approval } waiting)
                {
                    var decision = ApprovalReply.Parse(prepared.Reply);
                    await progress.StepAsync(decision is ApprovalDecision.Once or ApprovalDecision.Always or ApprovalDecision.AlwaysPattern or ApprovalDecision.AlwaysAll
                        ? Lang.T("🔐 Izin diberikan, rencana dilanjutkan", "🔐 Permission given, the plan goes on")
                        : decision is ApprovalDecision.Rehearse && approval.Request.AllowRehearse
                            ? Lang.T("🧪 Latihan lokal dulu, eksekusi menunggu izin berikutnya", "🧪 Local rehearsal first, running waits for the next permission")
                            : Lang.T("🔐 Izin ditolak, planner mencari jalan lain", "🔐 Permission denied, the planner looks for another way"), cancellationToken, hang: 3);
                    planning = await plannerAgent.ResumeApprovalAsync(plannerInput, waiting.Conversation, approval, decision, prepared.Reply ?? string.Empty, recorder, progress, cancellationToken);
                }
                else if (prepared.Resume is { } resume)
                {
                    await progress.StepAsync(Lang.T("💬 Jawaban diterima, rencana dilanjutkan", "💬 Answer received, the plan goes on"), cancellationToken, hang: 3);
                    planning = await plannerAgent.ResumeAsync(plannerInput, resume.Conversation,
                        prepared.PlannerAnswer ?? resume.Question.AnswerFor(prepared.Reply ?? string.Empty), recorder, progress, cancellationToken);
                }
                else
                {
                    planning = await plannerAgent.PlanAsync(plannerInput, recorder, progress, cancellationToken);
                }
            }
            catch
            {
                // Committed tasks already running finish before the thread ends: no file changes after it.
                await stream.DrainAsync();
                throw;
            }
            planClock.Stop();
            if (planning.Pause is not null && stream.Executed > 0)
            {
                // The thread waits for the developer with nothing running.
                await progress.StepAsync(Lang.T($"⏳ menunggu {stream.Executed} tugas yang sudah di-commit selesai sebelum bertanya", $"⏳ waiting for {stream.Executed} committed task(s) to finish before asking"), cancellationToken, hang: 3);
                await stream.DrainAsync();
            }
            planner = planning.Node;
            var time = Seconds(planClock.ElapsedMilliseconds);
            var planningEnd = progress.Compact ? time : Lang.T($"{time} · {planning.Steps} giliran · {progress.Tools} panggilan tool", $"{time} · {planning.Steps} turns · {progress.Tools} tool calls");
            if (progress.Detailed)
                planningEnd += $" · {PlanningTimes(planning)} · {FinalReport.Tokens(planning.Tokens)} token"
                    + (planning.ToolsNodeTokens > 0 ? $" · sub-agent {FinalReport.Tokens(planning.ToolsNodeTokens)}" : string.Empty);
            if (planning.Pause is not null) planningEnd += Lang.T(" · menunggu jawaban developer", " · waiting for the developer's answer");
            await progress.StepAsync(planningEnd, cancellationToken, last: true);

            if (planning.Pause is { } pause)
                return await AwaitAnswerAsync(recorder, progress, project, request, planning, pause, unitTests, planClock, total, cancellationToken);

            var plan = planning.Plan!;
            try
            {
                if (plan.Tasks.Count > 0 && await CheckTeamAsync(prepared, plannerInput, planning, recorder, progress, planClock, total, cancellationToken) is { } held)
                    return held;
            }
            catch
            {
                await stream.DrainAsync();
                throw;
            }
            recorder.Workflow.SetPath(WorkflowPaths.ForPlan(plan, recorder.Workflow.Path));
            benchmark.Plan(plan);
            // The planner's dev servers served the investigation; the change and its testing need them gone (stale code, busy ports).
            StopBackgroundProcesses(recorder);
            // The developer allowed the plan's folders outside the project root (once or always).
            scope.AllowWrites(plan.OutsideFolders ?? []);
            // A project without a test project keeps the session only for the test project and tests the plan adds.
            if (unitTests is { Suites.Count: 0 } && plan.Tests?.New is not { Count: > 0 }) unitTests = null;
            await recorder.UpdateThreadAsync(t =>
            {
                t.PlannerModel = planner.Model;
                t.PlanJson = plan.ToJson();
                t.PlanSummary = Truncate(plan.Summary, 2000);
                t.PlannerSteps = planning.Steps;
                t.PlannerTokens = planning.Tokens;
                t.PlannerCachedTokens = planning.CachedTokens;
                t.ToolsNodeTokens = planning.ToolsNodeTokens;
                t.InvestigationJson = recorder.Investigation.ToJson();
                t.PlanningMs = (t.PlanningMs ?? 0) + planClock.ElapsedMilliseconds;
                AddPlanningTimes(t, planning);
            });

            if (plan.Tasks.Count == 0)
            {
                // The developer only wants the existing behaviour tested: unit tests and/or the running app.
                var testOnly = (unitTests is not null && plan.Tests is { Run.Count: > 0 }) || (tester is not null && plan.Test is { IsRunnable: true });
                if (testOnly)
                {
                    var onlyPipeline = new Pipeline(recorder, progress, request, project, executors, wrapper, wrapper ?? planner, scope, settings,
                        journal, total, KeepContext: true, planning.MemoriesUsed, tester, unitTests);
                    return await TestOnlyAsync(onlyPipeline, plan, cancellationToken);
                }

                // The baseline may still run; its results reach the catalog when it ends, without holding up the answer.
                if (unitTests is not null) _ = Task.Run(() => unitTestStage.FinishAsync(unitTests, plan, null, thread.Id, recorder, CancellationToken.None), CancellationToken.None);
                var answer = string.IsNullOrWhiteSpace(plan.Answer) ? plan.Summary : plan.Answer;
                await progress.FinalAsync(answer, cancellationToken);
                recorder.Log(ActivityLevel.Success, Lang.T("Planner menjawab langsung tanpa tugas eksekusi.", "The planner answered directly without execution tasks."));
                await FinishAsync(recorder, ThreadStatus.Completed, answer, total, 0, null);
                var memory = await ExtractMemoryAsync(wrapper ?? planner, thread, plan, null, answer, cancellationToken);
                await FooterAsync(progress, request, settings, recorder, ThreadStatus.Completed, total, planning.MemoriesUsed, memory, cancellationToken);
                // "commit and push this change": the plan has no tasks, only a publish section.
                await PublishAsync(request, project, thread, plan, settings, progress, cancellationToken);
                ScheduleContextKeeping(thread, request);
                return new ThreadResult(thread.Id, ThreadStatus.Completed, progress.Transcript, TotalTokens(thread));
            }

            if (executors.Count == 0) throw new OrchestrationException(Lang.T("Belum ada node Executor aktif. Tambahkan di menu Node.", "No active Executor node yet. Add one in the Node menu."));

            await ReportPlanAsync(progress, plan, cancellationToken);
            var early = stream.Executed > 0
                ? Lang.T($" {stream.Executed} di antaranya sudah berjalan selama planning ({stream.Batches} batch).", $" {stream.Executed} of them already ran during planning ({stream.Batches} batches).")
                : string.Empty;
            recorder.Log(ActivityLevel.Info, Lang.T($"Rencana: {plan.Tasks.Count} tugas, {plan.Contract.Count} item kontrak.{early} {plan.Summary}", $"Plan: {plan.Tasks.Count} tasks, {plan.Contract.Count} contract items.{early} {plan.Summary}"));

            // The baseline covers every test the plan concerns before its files change (BaselineAsync); the tasks
            // committed during planning had theirs before they ran.
            try
            {
                await stream.PrepareFinalAsync(plan, cancellationToken);
            }
            catch
            {
                await stream.DrainAsync();
                throw;
            }

            // 2. Execute in parallel, together with the committed tasks still running.
            await recorder.UpdateThreadAsync(t => t.Status = ThreadStatus.Executing);
            await progress.PhaseAsync("🚀", Lang.T($"Eksekusi · {executors.Count} executor paralel", $"Execution · {executors.Count} parallel executors"), cancellationToken);
            var execution = await stream.RunAsync();

            await recorder.UpdateThreadAsync(t =>
            {
                t.ExecutionWallMs = execution.WallMs;
                t.ExecutionSumMs = execution.SumMs;
                t.ExecutorTokens = execution.Tokens;
            });
            await ReportSpeedAsync(progress, execution, cancellationToken);

            // 3. Verify (build, review, unit tests), 4. test, 5. wrap.
            var triage = unitTests is null ? null : (await nodeService.GetActiveAsync(NodeRole.Tester, cancellationToken)).FirstOrDefault();
            var pipeline = new Pipeline(recorder, progress, request, project, executors, wrapper, wrapper ?? planner, scope, settings, journal, total, KeepContext: true,
                planning.MemoriesUsed, tester, unitTests, triage);
            return await CompleteAsync(pipeline, plan, execution, plan.Tasks.Count + 1, 1, cancellationToken);
        }, cancellation);
    }
}
