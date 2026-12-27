namespace AIThread.Common.DTOs;

public sealed record ScanBatchRequest(Guid[] ProjectIds, string Mode);

public sealed record ScanJobDto(Guid Id, Guid ProjectId, string Mode, string State, DateTime QueuedAt,
    DateTime? StartedAt = null, DateTime? FinishedAt = null, string? Message = null);
