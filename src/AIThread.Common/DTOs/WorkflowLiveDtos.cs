namespace AIThread.Common.DTOs;

public sealed record WorkflowLiveRequest(Guid ThreadId, Guid FirstNodeId, Guid SecondNodeId, bool Consent, int MaxTasks = 1);

// Aggregate only: never return task text, file content, model output or provider errors.
public sealed record WorkflowLiveDto(Guid ThreadId, int Tasks, IReadOnlyList<WorkflowLiveNodeDto> Nodes);

// Applicable counts changed, applicable patches, not correct solutions. Errors are calls without a usable response.
public sealed record WorkflowLiveNodeDto(Guid NodeId, string Model, int Applicable, int Errors, long ElapsedMs, long Tokens);
