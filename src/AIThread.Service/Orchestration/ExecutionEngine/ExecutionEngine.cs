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

// Runs the task DAG. Ready tasks get free start slots by longest known downstream chain, then by plan order.
// Tasks whose dependency failed are skipped, not attempted. More tasks can arrive through ExecutionFeed.
// Delete and move tasks are done by FileOperations without a model.
public sealed partial class ExecutionEngine(IExecutorAgent executor, INodeConcurrencyLimiter limiter, IFileOperations fileOperations,
    IModelHealth health, IExecutorRouting routing, IEnumerable<ICliEngine> cliEngines, INodeCaller caller,
    INodePromptBuilder prompts, ISecretGuard secrets, IWorkflowOptimizer optimizer) : IExecutionEngine
{
    private static string NoModel => Lang.T("tanpa model", "no model");

    private readonly object _dispatch = new();
    private readonly Dictionary<string, ICliEngine> _cli = cliEngines.ToDictionary(engine => engine.Tool, StringComparer.OrdinalIgnoreCase);
    private int _roundRobin;

    private sealed record PreparedEdit(AiNode? Node, TextFileState State, string? Reply, int Tokens);

    private sealed record ScheduledTask(PlanTask Task, ThreadTask Entity, ThreadPlan Plan, int Order)
    {
        public int Rank { get; set; }
        public int Successors { get; set; }
        public long? Released { get; init; }
        public long? ReadyAt { get; set; }
        public string? Decision { get; set; }
        public string? Group { get; set; }
        public long? Started { get; set; }
        public long? Ended { get; set; }
        public long QueueMs { get; set; }
        public long BackendMs { get; set; }
        public long GenerateMs { get; set; }
        public long ApplyMs { get; set; }
        public bool Overloaded { get; set; }
    }

    // A feed may grow during planning. Until it closes only the completed count is known.
    private sealed class TaskLine(ExecutionRequest request, ClientProgress progress, int seeded)
    {
        private int _done = seeded;
        private int _active;
        private int _total = request.Feed is null ? request.Plan.Tasks.Count : 0;
        private readonly List<ThreadTask>? _timeline = progress.ShowTimeline && !request.Nested ? [] : null;

        public void SetTotal(int count) => Volatile.Write(ref _total, count);
        public void Started() => Interlocked.Increment(ref _active);

        public Task WriteAsync(ThreadTask task, string target, CancellationToken token)
        {
            if (task.Status != ThreadTaskStatus.Skipped) Interlocked.Decrement(ref _active);
            return progress.TaskSnapshotAsync(() =>
            {
                var done = ++_done;
                if (task.StartedAt is not null && task.CompletedAt is not null) _timeline?.Add(task);
                if (progress.Compact && task.Status == ThreadTaskStatus.Succeeded) return string.Empty;
                var total = Volatile.Read(ref _total);
                var meter = total > 0
                    ? (progress.Visual ? CliGraphics.Bar(done, total, 10) + " " : "") + $"{done}/{total}"
                    : Lang.T($"{done} selesai", $"{done} finished");
                var status = task.Status switch
                {
                    ThreadTaskStatus.Succeeded => progress.Visual ? "✓" : "OK",
                    ThreadTaskStatus.Skipped => Lang.T("lewat", "skip"),
                    _ => progress.Visual ? "✗" : Lang.T("gagal", "failed")
                };
                var line = $"{meter}  {status} {task.TaskKey}  {ClientProgress.CompactPath(target, 36)}";
                if (task.DurationMs is { } ms)
                    line += $"  {task.Model ?? NoModel}  {FinalReport.Duration(TimeSpan.FromMilliseconds(ms))}";
                if (progress.ShowTimeline && !request.Nested)
                {
                    var active = Volatile.Read(ref _active);
                    line += Lang.T($"  {active} aktif", $"  {active} active");
                }
                if (progress.Detailed && task.Tokens > 0) line += $"  {FinalReport.Tokens(task.Tokens)} token";
                var note = task.Error ?? (progress.Detailed ? task.Summary : null);
                if (!string.IsNullOrWhiteSpace(note)) line += "\n" + note.ReplaceLineEndings(" ");
                return line;
            }, request.Nested, token);
        }

        public Task TimelineAsync(CancellationToken token)
        {
            if (_timeline is not { Count: > 0 }) return Task.CompletedTask;
            var first = _timeline.Min(t => t.StartedAt!.Value);
            var last = _timeline.Max(t => t.CompletedAt!.Value);
            if (last <= first) return Task.CompletedTask;
            var header = Lang.T("Linimasa tugas", "Task timeline") + $"  0s – {FinalReport.Duration(last - first)}";
            var lines = _timeline.OrderBy(t => t.Order).Select(t =>
                $"{ClientProgress.Pad(t.TaskKey, 6)} │{CliGraphics.Timeline(t.StartedAt!.Value, t.CompletedAt!.Value, first, last, 24)}│ {ClientProgress.CompactPath(t.FilePath, 38)}");
            return progress.TextAsync(header + "\n" + string.Join('\n', lines), token);
        }
    }
}
