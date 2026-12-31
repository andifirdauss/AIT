using System.Diagnostics;
using AIThread.Common.Entities;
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
        var recorder = new ThreadRecorder(dbFactory, eventBus, activityLog, thread, registry);
        recorder.Workflow.SetRequest(request);
        // Count secrets masked before they reach the models.
        using var secretTally = secrets.BeginTally();

        RuntimeSettings settings;
        try
        {
            settings = await settingService.GetRuntimeAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            registry.Complete(thread.Id);
            var failed = new ClientProgress(observer, false);
            await failed.AnchorAsync(prepared.Project.Name, thread.Id, CancellationToken.None);
            return await FailAsync(recorder, failed, total, Lang.T($"Pengaturan tidak dapat dibaca: {ex.Message}", $"Settings cannot be read: {ex.Message}"));
        }

        var progress = new ClientProgress(observer, settings);
        return await GuardAsync(recorder, progress, total, request, keepContext: true, async () =>
        {
            var project = prepared.Project;
            await progress.AnchorAsync(project.Name, thread.Id, cancellationToken);

            var scope = new WorkspaceScope(project.RootPath, ProjectLocator.IgnoredDirectoriesFor(project.Stacks));
            if (prepared.Resume is null && ImpactRequest.Only(request.Prompt))
                return await ImpactOnlyAsync(request, project, settings, scope, recorder, progress, total, cancellationToken);

            await using var session = team.Start(project, scope, recorder, settings.EffectiveDeveloperName);
            recorder.Team = session;
            // The first active planner plans; its fallback chain takes over when it is rate limited or down.
            var planners = await nodeService.GetActiveAsync(NodeRole.Planner, cancellationToken);
            var planner = planners.FirstOrDefault()
                          ?? throw new OrchestrationException(Lang.T("Belum ada node Planner aktif. Tambahkan di menu Node.", "No active Planner node yet. Add one in the Node menu."));
            var wrapper = (await nodeService.GetActiveAsync(NodeRole.Wrapper, cancellationToken)).FirstOrDefault();
            // A clarification is not a new instruction to perform changes. Keep the original read-only boundary.
            var gitOnly = prepared.Resume is { } resumed ? resumed.Conversation.GitOnly : RequestText.GitOnly(request);
            var answerOnly = prepared.Resume?.Conversation.AnswerOnly ?? (gitOnly is null && RequestText.AnswerOnly(request));
            // Git operations can ask for command approval but never accept executor work. Unlike an explicit test
            // opt-out, this boundary must not suppress verification when retrying a plan with real tasks.
            var noEdits = answerOnly || gitOnly is not null;
            var skipTests = ThreadTestPolicy.Skip(request.Prompt);
            var tester = skipTests || noEdits ? null : await AutoTesterAsync(planner, recorder, progress, cancellationToken);

            // 0. The project's unit tests: missing ones come back, and the related ones run while the planner plans.
            var resumedTests = prepared.Resume?.Conversation.UnitTests;
            if (prepared.Resume is { } continuation) recorder.Lessons = continuation.Conversation.Lessons;
            var resolvingTeam = prepared.Resume?.Question.Approval?.Team is not null;
            var earlier = prepared.Resume?.Conversation.Committed;
            var unitTests = skipTests || noEdits ? null : resolvingTeam ? resumedTests : resumedTests ?? await unitTestStage.OpenAsync(project, settings, cancellationToken);
            // Every write is journaled, including tasks that run while the planner plans.
            var journal = new FileJournal(dbFactory, thread.Id, scope, artifacts) { Workflow = recorder.Workflow };
            if (unitTests is not null) unitTests.AttachJournal(journal, earlier is { Executed: true } && resumedTests is null);
            var (codeMap, labelsFromSession, promptFiles, previousTurn, previousDocumentationFiles) = resolvingTeam || gitOnly is not null
                ? (Array.Empty<Memory.CodeMapHit>(), null, Array.Empty<string>(), null, Array.Empty<string>())
                : await PromptCodeMapAsync(project, request, thread.Id, cancellationToken);
            if (previousDocumentationFiles.Count > 0 && DocumentationEdit.IsFollowUp(request.Prompt))
                recorder.Workflow.SetRequest(request, documentationFollowUp: true);
            var context = new PlannerInput(request, project, planners, scope, settings, CodeMap: codeMap, LabelsFromSession: labelsFromSession,
                Files: promptFiles, UnitTests: unitTests) { AnswerOnly = answerOnly, GitOnly = gitOnly };
            if (prepared.Resume is null && !noEdits && (ImpactAnalysis.Needed(context) || RequestText.HighRisk(request.Prompt)))
            {
                var report = await ImpactReportAsync(context, cancellationToken);
                recorder.Log(ActivityLevel.Info, report);
                if (ImpactAnalysis.Requested(request.Prompt))
                    await progress.NoticeAsync(Lang.T("Analisis dampak", "Impact analysis") + "\n" + report, cancellationToken);
                context = context with { Impact = report };
            }
            var path = WorkflowPaths.ForRequest(context);
            if (path == WorkflowPath.Fast && promptFiles.Count == 1 && !recorder.Workflow.DocumentationOnly)
                context = context with { FocusedMember = RequestText.FocusMember(request.Prompt) };
            var direct = prepared.Resume is { Question.Approval.Team: not null, Question.Approval.Plan: { Direct: true } accepted } ? accepted
                : prepared.Resume is null && !noEdits && (path != WorkflowPath.Deep || recorder.Workflow.DocumentationOnly) ? DirectEdit.TryPlan(context with { AutoTesting = tester is not null },
                    recorder.Workflow.DocumentationOnly, previousDocumentationFiles) : null;
            if (direct is not null && DocumentationEdit.IsFollowUp(request.Prompt))
                recorder.Workflow.SetRequest(request, documentationFollowUp: true);
            // Drive a cohesive edit with the planning model, not one unrelated cheap model per file. Preserve regular
            // executor routing for all other work; coordinated documentation prefers the planner as well.
            IReadOnlyList<AiNode> executors = noEdits ? [] : direct is not null || recorder.Workflow.DocumentationOnly
                ? [planner] : await nodeService.GetActiveAsync(NodeRole.Executor, cancellationToken);
            if (prepared.Resume is null) benchmark.Configure(planner, executors, wrapper, tester, settings);
            var skipChanges = resolvingTeam || direct is not null || gitOnly is not null;
            var sessionChanges = skipChanges ? null : await SessionChangesAsync(project, request.Session, thread.Id, cancellationToken);
            // What the working tree holds that no AIT thread wrote (another CLI, an IDE): memory does not know it yet.
            var outsideChanges = skipChanges ? null : await gitChanges.OutsideChangesAsync(project.ProjectId, cancellationToken);
            // Without a test project there is nothing to restore into or to run before the change.
            if (!resolvingTeam && resumedTests is null && unitTests is { Suites.Count: > 0, BaselineClosed: false })
            {
                // Recovery may write test source; a documentation-only thread must not broaden its write scope.
                if (!recorder.Workflow.DocumentationOnly)
                    await RestoreUnitTestsAsync(unitTests, executors, scope, settings, recorder, progress, cancellationToken);
                unitTestStage.StartBaseline(unitTests, promptFiles.Concat(codeMap.Select(h => h.Path)).ToList(), codeMap.Select(h => h.Module).Distinct().ToList(),
                    recorder, cancellationToken);
            }

            // The batches the planner commits before its final plan (commit_tasks); a resumed planner goes on with its own.
            // A routine multi-file batch can run early. Hold high-impact changes until the full plan is checked.
            var executeEarly = settings.EarlyExecution && context.Impact is null && !RequestText.HighRisk(request.Prompt)
                && prepared.Resume?.Conversation.DeferEarly != true;
            var stream = new PlanStream(executionEngine, recorder, progress, executors, scope, settings, journal, executeEarly, BaselineAsync, cancellationToken,
                earlier, earlier is { Executed: true } ? await EarlierResultsAsync(thread.Id, cancellationToken) : null)
            {
                Recovery = new RecoveryCheckpoint(project, thread, protection)
            };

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
                CanApprove = !answerOnly && canApprove,
                Databases = answerOnly || skipChanges ? null : await DatabasesAsync(project.ProjectId, cancellationToken),
                OutsideChanges = outsideChanges, Stream = stream
            };
            recorder.Workflow.SetPath(direct is null ? path : WorkflowPath.Direct);
            // Keep the real stream for team checks and final dispatch, not in the tool set of a focused turn.
            var turn = noEdits || context.FocusedMember is not null && earlier is null ? plannerInput with { Stream = null } : plannerInput;
            var planClock = Stopwatch.StartNew();
            PlanningResult planning;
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
                    if (decision is { } proposed && !approval.Request.Offers(proposed)) decision = ApprovalDecision.Deny;
                    await progress.NoticeAsync(decision is ApprovalDecision.Once or ApprovalDecision.Always or ApprovalDecision.AlwaysPattern or ApprovalDecision.AlwaysAll
                        ? Lang.T("Izin diberikan", "Permission granted")
                        : decision is ApprovalDecision.Rehearse && approval.Request.AllowRehearse
                            ? Lang.T("Latihan lokal dulu, eksekusi menunggu izin berikutnya", "Local rehearsal first, execution awaits permission")
                            : Lang.T("Izin ditolak", "Permission denied"), cancellationToken);
                    planning = await plannerAgent.ResumeApprovalAsync(turn, waiting.Conversation, approval, decision, prepared.Reply ?? string.Empty, recorder, progress, cancellationToken);
                }
                else if (prepared.Resume is { } resume)
                {
                    planning = await plannerAgent.ResumeAsync(turn, resume.Conversation,
                        prepared.PlannerAnswer ?? resume.Question.AnswerFor(prepared.Reply ?? string.Empty), recorder, progress, cancellationToken);
                }
                else if (direct is not null)
                {
                    recorder.Workflow.Bind(project, scope, request, secrets);
                    planning = new PlanningResult(direct, 0, 0, 0, planner);
                }
                else
                {
                    planning = await plannerAgent.PlanAsync(turn, recorder, progress, cancellationToken);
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
                await stream.DrainAsync();
            }
            planner = planning.Node;

            if (planning.Pause is { } pause)
                return await AwaitAnswerAsync(recorder, progress, project, request, planning, pause, unitTests, planClock, total, cancellationToken);

            var plan = planning.Plan!;
            ThreadTestPolicy.ApplyRequestedTests(plan, unitTests);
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
            var storedPlan = await stream.StorePlanAsync(plan, cancellationToken);
            await recorder.UpdateThreadAsync(t =>
            {
                t.PlannerModel = planner.Model;
                t.PlanJson = storedPlan;
                t.PlanSummary = Truncate(plan.Summary, 2000);
                t.PlannerSteps = planning.Steps;
                t.PlannerTokens = planning.Tokens;
                t.PlannerCachedTokens = planning.CachedTokens;
                t.ToolsNodeTokens = planning.ToolsNodeTokens;
                t.InvestigationJson = recorder.Investigation.ToJson();
                if (direct is null)
                {
                    t.PlanningMs = (t.PlanningMs ?? 0) + planClock.ElapsedMilliseconds;
                    AddPlanningTimes(t, planning);
                }
            });

            if (direct is null)
            {
                var count = plan.Tasks.Count;
                var planned = count == 0 ? Lang.T("tanpa tugas", "no tasks") : Lang.T($"{count} tugas", count == 1 ? "1 task" : $"{count} tasks");
                await progress.StageAsync("Planner", planned, thread.PlanningMs ?? planClock.ElapsedMilliseconds, cancellationToken);
            }

            if (plan.Tasks.Count == 0)
            {
                // The developer only wants the existing behaviour tested: unit tests and/or the running app.
                var testOnly = (unitTests is not null && plan.Tests is { Run.Count: > 0 }) || (tester is not null && plan.Test is { IsRunnable: true });
                if (testOnly)
                {
                    var onlyPipeline = new Pipeline(recorder, progress, request, project, executors, wrapper, wrapper ?? planner, scope, settings,
                        journal, total, KeepContext: true, tester, unitTests);
                    return await TestOnlyAsync(onlyPipeline, plan, cancellationToken);
                }

                // The baseline may still run; its results reach the catalog when it ends, without holding up the answer.
                if (unitTests is not null) _ = Task.Run(() => unitTestStage.FinishAsync(unitTests, plan, null, thread.Id, recorder, CancellationToken.None), CancellationToken.None);
                var answer = string.IsNullOrWhiteSpace(plan.Answer) ? plan.Summary : plan.Answer;
                await progress.FinalAsync(answer, cancellationToken);
                recorder.Log(ActivityLevel.Success, Lang.T("Planner menjawab langsung tanpa tugas eksekusi.", "The planner answered directly without execution tasks."));
                await FinishAsync(recorder, ThreadStatus.Completed, answer, total, 0, null);
                var memory = await ExtractMemoryAsync(wrapper ?? planner, thread, plan, null, answer, cancellationToken);
                await ReportNoticesAsync(progress, recorder, memory, cancellationToken);
                // "commit and push this change": the plan has no tasks, only a publish section.
                var publishChoice = await PublishAsync(request, project, thread, plan, settings, progress, cancellationToken);
                ScheduleContextKeeping(thread, request);
                return new ThreadResult(thread.Id, ThreadStatus.Completed, progress.Transcript, TotalTokens(thread)) { NativeChoice = publishChoice };
            }

            if (executors.Count == 0) throw new OrchestrationException(Lang.T("Belum ada node Executor aktif. Tambahkan di menu Node.", "No active Executor node yet. Add one in the Node menu."));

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
            var execution = await stream.RunAsync();

            await recorder.UpdateThreadAsync(t =>
            {
                t.ExecutionWallMs = execution.WallMs;
                t.ExecutionSumMs = execution.SumMs;
                t.ExecutorTokens = execution.Tokens;
            });
            await progress.ExecutionAsync(execution, cancellationToken);

            // 3. Verify (build, review, unit tests), 4. test, 5. wrap.
            var triage = unitTests is null ? null : (await nodeService.GetActiveAsync(NodeRole.Tester, cancellationToken)).FirstOrDefault();
            var pipeline = new Pipeline(recorder, progress, request, project, executors, wrapper, wrapper ?? planner, scope, settings, journal, total, KeepContext: true,
                tester, unitTests, triage, skipTests);
            return await CompleteAsync(pipeline, plan, execution, plan.Tasks.Count + 1, 1, cancellationToken);
        }, cancellation);
    }
}
