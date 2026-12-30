using System.Text.Json.Serialization;
using AIThread.Common.Enums;

namespace AIThread.Common.DTOs;

public sealed record PromptSectionDto(string Kind, string Text, int EstimatedTokens);
public sealed record PromptRevisionDto(Guid Id, string Label, string Instructions, DateTimeOffset CreatedAt);
public sealed record PromptInspectorDto(Guid NodeId, NodeRole Role, string Model, string EffectivePrompt,
    IReadOnlyList<PromptSectionDto> Sections, int EstimatedTokens, IReadOnlyList<string> Warnings,
    IReadOnlyList<PromptRevisionDto> Revisions, Guid? ActiveRevisionId);
public sealed record SavePromptRevisionRequest(string Label, string Instructions);
public sealed record ActivatePromptRevisionRequest([property: JsonRequired] Guid? RevisionId);
public sealed record PromptComparisonCase(string Input, string Expected);
public sealed record ComparePromptRevisionsRequest(Guid RevisionA, Guid RevisionB, IReadOnlyList<PromptComparisonCase> Cases, bool Consent = false);
public sealed record PromptComparisonRunDto(int CaseNumber, bool Passed, string? Output, string? Error,
    int? InputTokens, int? OutputTokens, long ElapsedMs);
public sealed record PromptComparisonArmDto(Guid RevisionId, IReadOnlyList<PromptComparisonRunDto> Runs);
public sealed record PromptComparisonDto(string Model, IReadOnlyList<PromptComparisonArmDto> Results);
