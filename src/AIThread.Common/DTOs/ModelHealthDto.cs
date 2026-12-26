namespace AIThread.Common.DTOs;

// Only stable categories go to the browser. Provider payloads may contain credentials or snippets of a prompt.
public record ModelHealthDto(string Status, string? Reason, int ConsecutiveFailures, DateTimeOffset? LastSuccess,
    DateTimeOffset? LastFailure, DateTimeOffset? RetryAt);
