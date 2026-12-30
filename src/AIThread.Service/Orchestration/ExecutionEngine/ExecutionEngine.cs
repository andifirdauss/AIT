using AIThread.Common.DTOs;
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
    // A verification or restore run, outside the primary execution timeline.
    bool Nested = false,
    // Tasks that arrive while the run goes on (the planner's commit_tasks batches): Plan and TaskEntities are then
    // ignored, and the run ends when the feed is complete and its tasks are done. Null: the run is Plan's tasks.
    ExecutionFeed? Feed = null);

public sealed record TaskResult(string TaskKey, string File, ThreadTaskStatus Status, string? Summary, string? Diff, string? Error, long DurationMs, int Tokens)
{
    internal DateTime? StartedAt { get; init; }
    internal DateTime? CompletedAt { get; init; }
}

public sealed record ExecutionSummary(IReadOnlyList<TaskResult> Results, long WallMs, long SumMs, int Tokens);

// Runs the task DAG. Ready tasks get free slots by critical path, distinct downstream work, then plan order.
// Tasks whose dependency failed are skipped, not attempted. More tasks can arrive through ExecutionFeed.
// Delete and move tasks are done by FileOperations without a model.
public sealed partial class ExecutionEngine(IExecutorAgent executor, INodeConcurrencyLimiter limiter, IFileOperations fileOperations,
    IModelHealth health, IExecutorRouting routing, IEnumerable<ICliEngine> cliEngines, INodeCaller caller,
    INodePromptBuilder prompts, ISecretGuard secrets, IWorkflowOptimizer optimizer) : IExecutionEngine
{
    private readonly object _dispatch = new();
    private readonly Dictionary<string, ICliEngine> _cli = cliEngines.ToDictionary(engine => engine.Tool, StringComparer.OrdinalIgnoreCase);
    private int _roundRobin;

    private sealed record PreparedEdit(AiNode? Node, TextFileState State, string? Reply, int Tokens);

    private sealed record ScheduledTask(PlanTask Task, ThreadTask Entity, ThreadPlan Plan, int Order)
    {
        public string? Kind { get; init; }
        public ExecutorKindDto? Evidence { get; init; }
        public long? EstimateMs { get; init; }
        public long Remaining { get; set; }
        public int Successors { get; set; }
        public HashSet<int>? Downstream { get; set; }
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
}
