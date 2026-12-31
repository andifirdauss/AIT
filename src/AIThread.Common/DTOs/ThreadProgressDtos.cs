using System.Text.Json.Serialization;
using AIThread.Common.Enums;

namespace AIThread.Common.DTOs;

// Safe to display in a terminal: no prompt, model response, command arguments, diff or tool payload.
public sealed record ThreadProgressDto(
    Guid ThreadId, string Project, ThreadStatus Status, DateTime CreatedAt, DateTime? CompletedAt,
    long? TotalMs, long? PlanningMs, long? ExecutionMs, long? VerificationMs, long? TestingMs, long? WrappingMs,
    int? PlannedTasks, IReadOnlyList<ProgressTaskDto> Tasks, string? Verification, int FixRounds,
    string? Summary, ProgressActivityDto? Activity, bool Enabled)
{
    public string? Testing { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProgressPerformanceDto? Performance { get; init; }

    // Explicit history only, including while waiting for permission. The first line is the aggregate.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RestoreWarnings { get; init; }
}

// Only explicit history. Labels and notes are localized summaries; no raw node names or tool arguments.
public sealed record ProgressPerformanceDto(IReadOnlyList<ProgressMetricDto> Metrics, IReadOnlyList<string> Notes);
public sealed record ProgressMetricDto(ThreadStatus Stage, string Label, long? Ms = null);

public sealed record ProgressTaskDto(string Key, string File, ThreadTaskStatus Status, DateTime? StartedAt,
    DateTime? CompletedAt, bool Fix);

// Text and Detail are localized, single-line activity labels. Urgent bypasses the initial delay (fallback, approval).
public sealed record ProgressActivityDto(DateTime StageStartedAt, DateTime At, string Text, string? Detail = null, bool Urgent = false);
