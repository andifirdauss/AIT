namespace AIThread.Common.DTOs;

public static class ExecutorRoutingMode
{
    public const string Capacity = "Capacity";
    public const string Recommendation = "Recommendation";
    public const string Adaptive = "Adaptive";
}

public record SaveExecutorRoutingRequest(string Mode);

// Part of the first attempt's benchmark. No paths, prompts, test names or model output.
public record ExecutorEvidenceDto(string Scope, IReadOnlyList<ExecutorTaskSampleDto> Tasks);
public record ExecutorTaskSampleDto(string TaskKey, Guid NodeId, string Model, string Kind, bool Corrected,
    bool? FirstPass = null, string? Check = null, long? DurationMs = null, string? Action = null);

public record ExecutorRoutingProjectDto(Guid Id, string Name);
public record ExecutorRoutingReportDto(ExecutorRoutingSnapshot Snapshot, Guid? ProjectId,
    IReadOnlyList<ExecutorRoutingProjectDto> Projects, int Days, int HistoryLimit, int MinimumSamples, int AdvantagePoints);

// One immutable view of the history per execution feed; health and free slots are checked again at dispatch.
public record ExecutorRoutingSnapshot(string Mode, string Scope, IReadOnlyList<ExecutorKindDto> Kinds);
public record ExecutorKindDto(string Kind, string? Check, IReadOnlyList<ExecutorModelDto> Models,
    Guid? RecommendedNodeId, string Reason, IReadOnlyList<ExecutorFinishDto>? FinishEstimates = null)
{
    public ExecutorProfileDto? Profile { get; init; }
    public IReadOnlyList<ExecutorKindDto>? Profiles { get; init; }
}

// Fixed categories only; do not expose paths, task instructions or dependency names in routing reports.
public record ExecutorProfileDto(string Language, string Stack, string Action, string Complexity);

public record ExecutorFinishDto(Guid NodeId, string Action, long DurationMs, int Samples);
public record ExecutorModelDto(Guid NodeId, string Name, string Model, int Passed, int Checked, int Unchecked,
    int ComparedPassed, int Compared, string? Unavailable)
{
    // Counts below are independent threads, not tasks. Rollbacks do not enter the check denominator.
    public int Threads { get; init; }
    public int Corrected { get; init; }
    public int RolledBack { get; init; }
    public double? WeightedPassRate { get; init; }
    public double? CorrectionRate { get; init; }
    public double? RollbackRate { get; init; }
    public long? MeanTokens { get; init; }
    public long? MeanDurationMs { get; init; }
    public int TokenSamples { get; init; }
    public int DurationSamples { get; init; }
}
