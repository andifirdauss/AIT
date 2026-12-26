using AIThread.Common.Localization;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed record ExecutionRequest(
    ThreadPlan Plan,
    IReadOnlyList<ThreadTask> TaskEntities,
    IReadOnlyList<AiNode> Executors,
    WorkspaceScope Scope,
    RuntimeSettings Settings,
    // Null when the changes need not be undoable (no thread to undo).
    FileJournal? Journal = null,
    // Fix tasks of a verification round: their progress lines sit under the round's entry instead of being entries.
    bool Nested = false,
    // Tasks that arrive while the run goes on (the planner's commit_tasks batches): Plan and TaskEntities are then
    // ignored, and the run ends when the feed is complete and its tasks are done. Null: the run is Plan's tasks.
    ExecutionFeed? Feed = null);

public sealed record TaskResult(string TaskKey, string File, ThreadTaskStatus Status, string? Summary, string? Diff, string? Error, long DurationMs, int Tokens);

public sealed record ExecutionSummary(IReadOnlyList<TaskResult> Results, long WallMs, long SumMs, int Tokens);

// Runs the task DAG: every task whose dependencies succeeded starts immediately, so the stage takes as long as
// the slowest chain — not the sum of all tasks. Tasks whose dependency failed are skipped, not attempted. Tasks may
// keep arriving while it runs (ExecutionFeed): each starts as soon as its dependencies are done.
// Delete and move tasks are done by FileOperations without a model.
public sealed partial class ExecutionEngine(IExecutorAgent executor, INodeConcurrencyLimiter limiter, IFileOperations fileOperations,
    IModelHealth health, IExecutorRouting routing) : IExecutionEngine
{
    private static string NoModel => Lang.T("tanpa model", "no model");

    private readonly object _dispatch = new();
    private int _roundRobin;

    // One progress line per finished task, in columns sized for the whole batch: icon, id, seconds, executor, text.
    private sealed record TaskLine(int IdWidth, int NodeWidth, bool Nested)
    {
        private const int SecondsWidth = 6;

        // Ids arriving later through a feed are not known yet: room for "T10" and the like.
        public static TaskLine For(ExecutionRequest request) => new(
            request.Plan.Tasks.Select(t => t.Id.Length).Append(request.Feed is null ? 2 : 3).Max(),
            request.Executors.Select(e => ClientProgress.DisplayWidth(e.Name)).Append(NoModel.Length).Max(),
            request.Nested);

        public Task WriteAsync(ClientProgress progress, string icon, string id, string seconds, string node, string text, CancellationToken cancellationToken)
        {
            var head = $"{icon} {ClientProgress.Pad(id, IdWidth)} {ClientProgress.PadLeft(seconds, SecondsWidth)}  {ClientProgress.Pad(node, NodeWidth)}  ";
            var hang = ClientProgress.DisplayWidth(head);
            var line = head + text.ReplaceLineEndings(" ");
            return Nested
                ? progress.DetailAsync(line, cancellationToken, hang: hang)
                : progress.StepAsync(line, cancellationToken, hang: hang);
        }
    }
}
