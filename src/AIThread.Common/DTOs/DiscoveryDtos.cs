namespace AIThread.Common.DTOs;

// Local evidence never grants access to another repository.
public sealed record IntegrationHint(string Name, string Kind, string Evidence, string[] Contracts, string? Remote = null);
public sealed record IntegrationProfile(string[] Names, string[] Contracts, string[] Modules, IntegrationHint[] Hints, bool Partial = false);
public sealed record RepositoryCandidate(string Name, Guid? ProjectId, string Path, string Reason, int Matches);
public sealed record RepositoryLink(Guid SourceId, string SourceName, int Depth, IntegrationHint Hint, string Status,
    Guid? TargetId, string? TargetName, bool ShareContext, bool Shared, RepositoryCandidate[] Candidates, bool Cycle = false);
public sealed record DiscoveryReport(Guid ProjectId, string ProjectName, string? Parent, string[] Workspaces,
    RepositoryLink[] Links, bool Partial, bool TeamAvailable, bool Pending);
public sealed record DiscoveryAction(string Action, Guid SourceId, string Name, Guid? TargetId = null, string? Path = null,
    string? Remote = null, bool ShareContext = false, bool ShareTeam = false, bool Confirm = false);
public sealed record TeamIntegration(string SourceKey, string TargetKey, string Name, string? Remote, string[] Contracts, string[] Modules, string Verification);
