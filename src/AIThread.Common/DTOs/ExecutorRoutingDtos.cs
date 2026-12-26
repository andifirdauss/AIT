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
    bool? FirstPass = null, string? Check = null);

public record ExecutorRoutingProjectDto(Guid Id, string Name);
public record ExecutorRoutingReportDto(ExecutorRoutingSnapshot Snapshot, Guid? ProjectId,
    IReadOnlyList<ExecutorRoutingProjectDto> Projects, int Days, int HistoryLimit, int MinimumSamples, int AdvantagePoints);

// One immutable view of the history per execution feed; health and free slots are checked again at dispatch.
public record ExecutorRoutingSnapshot(string Mode, string Scope, IReadOnlyList<ExecutorKindDto> Kinds);
public record ExecutorKindDto(string Kind, string? Check, IReadOnlyList<ExecutorModelDto> Models,
    Guid? RecommendedNodeId, string Reason);
public record ExecutorModelDto(Guid NodeId, string Name, string Model, int Passed, int Checked, int Unchecked,
    int ComparedPassed, int Compared, string? Unavailable);
