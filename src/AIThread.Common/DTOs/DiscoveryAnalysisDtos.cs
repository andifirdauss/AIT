namespace AIThread.Common.DTOs;

// Locations are scanner-owned. The model may select candidates, never file paths, permissions or confidence.
public sealed record IntegrationSite(string Path, int Line, string Kind, string? Contract = null);
public sealed record DiscoveryEvidence(Guid ProjectId, string Path, int Line, string Kind, string? Contract);
public sealed record DiscoveryPreferences(bool Enabled = false, bool OnChange = true, bool UseTeam = true);
public sealed record IntegrationAdvice(string Category, string Confidence, Guid? TargetId, string? ReasonId,
    string? ReasonEn, DiscoveryEvidence[] Evidence, string Fingerprint, string Origin);
public sealed record DiscoverySelection(Guid SourceId, string Name, Guid TargetId, string Fingerprint);
public sealed record DiscoveryReview(DiscoverySelection[] Selections, bool Confirm = false);
public sealed record DiscoveryConsent(bool Enabled, bool OnChange = true, bool UseTeam = true, bool Confirm = false);
public sealed record DiscoveryAnalysisRequest(Guid? SourceId = null, string? Name = null, string? Note = null);
public sealed record DiscoveryExcerpt(string Path, int Line, int FirstLine, string[] Lines);
