using AIThread.Common.Options;
using AIThread.Service.Interfaces;
using AIThread.Service.Workspace;
using Microsoft.Extensions.Options;

namespace AIThread.Service.Orchestration;

public sealed record ExecutorJob(
    ThreadPlan Plan,
    PlanTask Task,
    NodeSlot InitialSlot,
    WorkspaceScope Scope,
    int MaxRetries,
    Func<string, Task> OnOutput,
    Func<int, Task> OnAttempt,
    // Records the file before and after each write, so the thread can be undone. Null = not undoable.
    FileJournal? Journal = null,
    // The executor's fallback node took over; later attempts stay on it.
    Func<NodeSwitch, Task>? OnSwitch = null,
    // prompt_cache_key shared by the executors of one thread, whose task messages start with the same plan section.
    string? CacheKey = null,
    // Ties the incident of a failed task to its thread (Log menu).
    Guid? ThreadId = null,
    Guid? ProjectId = null)
{
    internal string Lessons { get; init; } = string.Empty;
    internal WorkflowContext? Workflow { get; init; }
    internal string DependencyContext { get; init; } = string.Empty;
    internal string? PreparedReply { get; init; }
    internal TextFileState? PreparedState { get; init; }
    internal bool UsedPreparedReply { get; set; }
}

public sealed record ExecutorOutcome(bool Success, string? Summary, string? Diff, string? Error, int Tokens, int Attempts);

// One try of the executor: its raw output and AIT's answer (the retry feedback).
public sealed record ExecutorAttempt(int Number, string Model, string? FinishReason, string Output, string Feedback);

// Cheap model, tiny scope: one file, the instruction, the contract and a few excerpts. Its SEARCH/REPLACE
// output is applied under a per-file lock against the file's current content; failures are fed back for a retry.
// The executor sees secrets as placeholders (SecretGuard); its edits get the values back just before they are applied.
// ExecutionEngine reserves the first slot. Further calls (including corrections) acquire their own.
public sealed partial class ExecutorAgent(
    INodeCaller caller,
    INodeService nodes,
    IFileLockProvider fileLocks,
    INodePromptBuilder prompts,
    ISecretGuard secrets,
    IDiagnosticsService diagnostics,
    IOptions<AIThreadOptions> options) : IExecutorAgent
{
    private const int ExcerptMargin = 40;
    private const int MaxContextLinesPerRef = 250;
    private const int MaxContextChars = 40_000;
    private readonly RecoveryMemory _recovery = new();

    private readonly record struct EditAttempt(RecoveryCause Cause = default, string Error = "", TextFileState? Current = null,
        IReadOnlyList<EditBlock>? Held = null, ExecutorOutcome? Outcome = null);
}
