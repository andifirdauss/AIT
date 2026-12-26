using AIThread.Common.Enums;

namespace AIThread.Common.DTOs;

// A rule id belongs to a page. The same number on another page must not merge their history or tests.
public record BusinessRuleDto(Guid PageId, string Title, string Module, int Version, string RuleId, string Text,
    bool Archived, bool Duplicate, IReadOnlyList<string> ActiveTests, IReadOnlyList<string> MissingTests);

public record BusinessRuleCatalogDto(int Total, IReadOnlyList<BusinessRuleDto> Rules);

public record BusinessRuleDetailDto(BusinessRuleDto Rule, IReadOnlyList<BusinessRuleRevisionDto> History,
    IReadOnlyList<BusinessRuleEnvironmentDto> Environments, IReadOnlyList<BusinessRuleLinkDto> Links,
    IReadOnlyList<BusinessRuleTestDto> Tests, IReadOnlyList<BusinessRuleTestDto> Candidates);

// Sources are those of this page revision, not proof that a thread implements this particular rule.
public record BusinessRuleRevisionDto(int Version, string Title, DateTime CreatedAt, BusinessEditKind EditKind,
    string? Author, string? Text, bool Duplicate, IReadOnlyList<BusinessRuleSourceDto> Sources);

public record BusinessRuleSourceDto(Guid ThreadId, bool Ingested, GitChangeState? State, IReadOnlyList<string> Commits);

// Version is the eligible wiki revision for the ref; a null Text means it does not contain this rule.
public record BusinessRuleEnvironmentDto(string Name, string Ref, int? Version, string? Text, bool Duplicate);

// Path and Line are resolved against the local code outline. Value alone is a wiki reference.
public record BusinessRuleLinkDto(string Kind, string Value, string? Path = null, int? Line = null);

public record BusinessRuleTestDto(Guid Id, string Number, string Title, string TestFile, string Method, UnitTestResult LastResult);
