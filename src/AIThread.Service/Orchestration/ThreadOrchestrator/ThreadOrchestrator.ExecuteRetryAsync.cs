using System.Diagnostics;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // A retry from chat updates the session context like a normal turn.
    private async Task<ThreadResult> ExecuteRetryAsync(PreparedRetry prepared, IThreadObserver observer, ThreadRequest? chat = null)
    {
        var thread = prepared.Thread;
        var plan = prepared.Plan;
        var direct = prepared.Recovery.Direct;
        var cancellationToken = prepared.Cancellation.Token;
        var recorder = new ThreadRecorder(dbFactory, eventBus, activityLog, thread, registry);
        var total = Stopwatch.StartNew();
        using var secretTally = secrets.BeginTally();
        var request = new ThreadRequest(thread.Source, thread.Prompt, null, chat?.ConversationContext, thread.WorkingDirectory, prepared.Project.ProjectId,
            thread.SessionId, chat?.Session, DashboardUrl: chat?.DashboardUrl);
        recorder.Workflow.SetRequest(request, documentationFollowUp: prepared.Recovery.DocumentationOnly);
        var skipTests = ThreadTestPolicy.Skip(request.Prompt) || chat is not null && ThreadTestPolicy.Skip(chat.Prompt);
        var keepContext = chat is not null;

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
        return await GuardAsync(recorder, progress, total, request, keepContext, async () =>
        {
            var project = prepared.Project;
            await progress.AnchorAsync(project.Name, thread.Id, cancellationToken);
            var wrapper = (await nodeService.GetActiveAsync(NodeRole.Wrapper, cancellationToken)).FirstOrDefault();
            var planner = (await nodeService.GetActiveAsync(NodeRole.Planner, cancellationToken)).FirstOrDefault();
            if (direct) recorder.Workflow.SetPath(WorkflowPath.Direct);
            IReadOnlyList<AiNode> executors = recorder.Workflow.UsePlannerForEdits && planner is not null && !prepared.Backup
                ? [planner] : await nodeService.GetActiveAsync(NodeRole.Executor, cancellationToken);
            if (prepared.Backup)
            {
                var backup = await BackupExecutorAsync(executors, prepared.Rows, cancellationToken);
                executors = [backup];
                await progress.NoticeAsync(Lang.T($"Executor cadangan: {backup.Name}", $"Backup Executor: {backup.Name}"), cancellationToken);
            }
            if (executors.Count == 0) throw new OrchestrationException(Lang.T("Belum ada node Executor aktif. Tambahkan di menu Node.", "No active Executor node yet. Add one in the Node menu."));
            var memoryNode = wrapper ?? planner;
            // The stored plan has a test section only when it was made with Auto Testing on.
            var tester = skipTests || plan.Test is null ? null : await AutoTesterAsync(planner, recorder, progress, cancellationToken);

            var scope = new WorkspaceScope(project.RootPath, ProjectLocator.IgnoredDirectoriesFor(project.Stacks))
                { RecoveryTargets = prepared.Recovery.Targets };
            recorder.Workflow.Bind(project, scope, request, secrets);
            await using var session = team.Start(project, scope, recorder, settings.EffectiveDeveloperName);
            recorder.Team = session;
            var overlap = await team.AnnounceAsync(session, prepared.RetryTasks, cancellationToken);
            if (overlap.Count > 0)
            {
                var files = string.Join(", ", overlap.Select(c => $"{c.File} ({c.Other.Developer})"));
                var message = Lang.T($"Percobaan ulang bersamaan dengan pekerjaan tim: {files}.", $"Retry overlaps active team work: {files}.");
                recorder.Log(ActivityLevel.Warning, message);
                throw new OrchestrationException(message + Lang.T(" Tunggu hingga pekerjaan tim selesai.", " Wait until the team finishes."));
            }
            var retryIds = prepared.RetryTasks.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var planIds = plan.Tasks.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            await recorder.UpdateThreadAsync(t =>
            {
                t.Status = ThreadStatus.Executing;
                t.RetryCount++;
                t.Error = null;
                t.FinalResponse = null;
                t.CompletedAt = null;
            });
            recorder.Log(ActivityLevel.Info,
                Lang.T($"Percobaan ulang ke-{thread.RetryCount}: {retryIds.Count} tugas dijalankan lagi dari rencana tersimpan ({string.Join(", ", retryIds)}); planner tidak dipanggil.", $"Retry #{thread.RetryCount}: {retryIds.Count} task(s) run again from the stored plan ({string.Join(", ", retryIds)}); the planner is not called."));
            await progress.NoticeAsync(Lang.T($"Percobaan ulang · {retryIds.Count} tugas", retryIds.Count == 1 ? "Retry · 1 task" : $"Retry · {retryIds.Count} tasks"), cancellationToken);

            // Fix tasks of the earlier verification that did not succeed: the new verification replaces them.
            foreach (var stale in prepared.Rows.Where(r => !planIds.Contains(r.TaskKey) && r.Status != ThreadTaskStatus.Succeeded))
            {
                await recorder.UpdateTaskAsync(stale, e =>
                {
                    e.Status = ThreadTaskStatus.Skipped;
                    e.Error = Lang.T("Digantikan oleh percobaan ulang: verifikasi dijalankan lagi.", "Replaced by a retry: verification runs again.");
                });
            }

            // Reset the rows of the tasks to run again; a thread that stopped before its tasks were created gets them now.
            var rowsByKey = prepared.Rows.ToDictionary(r => r.TaskKey, StringComparer.OrdinalIgnoreCase);
            var nextOrder = prepared.Rows.Count == 0 ? 1 : prepared.Rows.Max(r => r.Order) + 1;
            var missing = prepared.RetryTasks.Where(t => !rowsByKey.ContainsKey(t.Id)).ToList();
            if (missing.Count > 0)
            {
                foreach (var created in await recorder.CreateTasksAsync(new ThreadPlan { Tasks = missing }, nextOrder)) rowsByKey[created.TaskKey] = created;
                nextOrder += missing.Count;
            }

            var entities = new List<ThreadTask>();
            foreach (var task in prepared.RetryTasks)
            {
                var row = rowsByKey[task.Id];
                await recorder.UpdateTaskAsync(row, e =>
                {
                    e.Status = ThreadTaskStatus.Pending;
                    e.Summary = null;
                    e.Diff = null;
                    e.Error = null;
                    e.Tokens = 0;
                    e.Attempts = 0;
                    e.FirstStartedAt ??= e.StartedAt;
                    e.StartedAt = null;
                    e.CompletedAt = null;
                    e.DurationMs = null;
                });
                entities.Add(row);
            }

            // Feed the original DAG, including After, transforms, and the successful dependency summaries.
            var retryPlan = new ThreadPlan
            {
                Direct = direct,
                Summary = plan.Summary,
                Contract = plan.Contract,
                Tasks = prepared.RetryTasks
            };

            // The developer allowed these folders for this thread when its plan was accepted.
            scope.AllowWrites(plan.OutsideFolders ?? []);
            var journal = new FileJournal(dbFactory, thread.Id, scope, artifacts) { Workflow = recorder.Workflow, Recovery = prepared.Recovery };
            var search = new MemorySearch(project.ProjectId, Text: string.Join(' ', prepared.RetryTasks.Select(t => t.File)) + " " + request.Prompt);
            recorder.Lessons = await memoryService.GetLessonsAsync(search, cancellationToken);
            var kept = prepared.Rows.Where(r => r.Status == ThreadTaskStatus.Succeeded).ToList();
            var feed = new ExecutionFeed(kept.Where(r => planIds.Contains(r.TaskKey)).Select(ToResult).ToList());
            feed.Add(new FeedBatch(retryPlan, retryPlan.Tasks, entities));
            feed.Complete();
            var all = await executionEngine.RunAsync(new ExecutionRequest(retryPlan, entities, executors, scope, settings, journal, Feed: feed), recorder, progress, cancellationToken);
            var fresh = all.Results.Skip(feed.Seeded.Count).ToList();
            var execution = new ExecutionSummary(fresh, all.WallMs, fresh.Sum(r => r.DurationMs), fresh.Sum(r => r.Tokens));
            await recorder.UpdateThreadAsync(t =>
            {
                t.ExecutionWallMs = (t.ExecutionWallMs ?? 0) + execution.WallMs;
                t.ExecutionSumMs = (t.ExecutionSumMs ?? 0) + execution.SumMs;
                t.ExecutorTokens += execution.Tokens;
            });
            await progress.ExecutionAsync(execution, cancellationToken);

            // Verification and the wrapper see the whole thread: the plan, fix tasks that succeeded before, and the new results.
            var tasks = plan.Tasks.Concat(kept.Where(r => !planIds.Contains(r.TaskKey)).Select(ToPlanTask)).ToList();
            var byKey = all.Results.ToDictionary(r => r.TaskKey, StringComparer.OrdinalIgnoreCase);
            var results = tasks.Select(t => byKey.TryGetValue(t.Id, out var result) ? result : ToResult(rowsByKey[t.Id])).ToList();
            var combined = new ExecutionSummary(results, execution.WallMs, execution.SumMs, execution.Tokens);
            var fullPlan = new ThreadPlan { Direct = direct, Summary = plan.Summary, Answer = plan.Answer, Contract = plan.Contract, Tasks = tasks, Test = skipTests ? null : plan.Test,
                OutsideFolders = plan.OutsideFolders };

            var pipeline = new Pipeline(recorder, progress, request, project, executors, wrapper, memoryNode, scope, settings, journal, total, keepContext,
                Tester: tester, TestsSkipped: skipTests);
            return await CompleteAsync(pipeline, fullPlan, combined, nextOrder, PreviousRounds(thread.VerificationJson, prepared.Rows) + 1, cancellationToken);
        }, prepared.Cancellation);
    }
}
