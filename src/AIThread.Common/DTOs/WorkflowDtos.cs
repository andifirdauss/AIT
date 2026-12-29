namespace AIThread.Common.DTOs;

// Timings use active thread time; no paths, file content, model output or task instructions.
public record WorkflowStepDto(string Key, IReadOnlyList<string> Requires, long ReadyMs, long StartMs, long EndMs,
    string? Model, string Decision, string Status, int Tokens, long NodeWaitMs, long BackendWaitMs, long GenerationMs,
    long ApplyMs, string? Group = null, bool Pressure = false, long? ReleasedMs = null);

public record WorkflowReplayDto(Guid ThreadId, IReadOnlyList<WorkflowStepDto> Steps, int? OriginalSlots, int Slots,
    long RecordedMs, long SimulatedMs, bool Legacy, long? VerificationMs);

public record WorkflowPolicyDto(string Mode = "observe", int Ceiling = 4);
public record WorkflowChangeDto(DateTime At, string Reason, WorkflowPolicyDto Before, int? PreviousLimit,
    WorkflowPolicyDto After, int? Limit, int Samples, double? PassRate);
public record WorkflowOptimizerDto(WorkflowPolicyDto Policy, int EffectiveLimit, int Maximum, int Samples,
    int PressureRuns, int Checked, int Passed, int Corrected, int? SuggestedLimit, string Reason,
    IReadOnlyList<WorkflowChangeDto> History);
public record WorkflowPolicyRequest(string Mode, int Ceiling, bool Confirm = false);
