using System.Text.Json.Nodes;

namespace AIThread.Common.DTOs;

public sealed record PromptTraceCallDto(Guid ThreadId, DateTimeOffset At, string Model, int Attempt, bool Truncated,
    string Messages, string Tools);

public sealed record PromptTraceDto(bool Enabled, IReadOnlyList<PromptTraceCallDto> Calls);

public sealed record PromptTraceToggleRequest(bool Enabled);
