namespace AIThread.Common.DTOs;

public sealed record TeamTarget(string Path, string? Symbol = null);
public sealed record TeamActivityDto(Guid ThreadId, string Developer, string? Branch, DateTime ExpiresAt, IReadOnlyList<TeamTarget> Targets);
public sealed record TeamOverviewDto(bool Shared, IReadOnlyList<TeamActivityDto> Active);
