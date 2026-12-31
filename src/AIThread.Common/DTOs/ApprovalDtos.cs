using AIThread.Common.Enums;

namespace AIThread.Common.DTOs;

// A standing permission ("allow always") of a project on this machine, for Project → Detail → AIT permissions.
public record ApprovalGrantDto(Guid Id, ApprovalKind Kind, string Target, string? CreatedBy, DateTime CreatedAt, DateTime? LastUsedAt, int UseCount);

// Pattern: the command pattern "allow always for the pattern" would save ("npm install *"); null when none is offered.
public record ApprovalItemDto(ApprovalKind Kind, string Target, string? Detail, string? Pattern = null);

// What a thread waits for the developer to allow, for the buttons on the thread page. Text is the card the CLI got.
// AllowPattern: the "always allow the pattern" option is offered (an item has a Pattern). AllowAll: "always allow every
// command of the project" is offered (an item is a command).
// AllowRehearse: a Prod database change, so "rehearse locally first" (ApprovalDecision.Rehearse) is offered.
public record PendingApprovalDto(IReadOnlyList<ApprovalItemDto> Items, string Reason, bool AllowAlways, string Text, bool AfterThread, bool AllowPattern = false, bool AllowAll = false,
    bool AllowRehearse = false, bool AllowIndependent = false, string? SeparateBranch = null)
{
    public string? Token { get; init; }
}

public record ApproveRequest(ApprovalDecision Decision, string? Token = null, string? Confirmation = null);
public sealed record ConfirmCommandsRequest(string Token);

// The token identifies this particular pause, not the thread or chat. An answer can be an option number or free text.
public sealed record ThreadInteractionDto(string Token, string Question, IReadOnlyList<string> Options, PendingApprovalDto? Approval);

public sealed record ThreadInteractionReply(string? Token, string? Answer = null, ApprovalDecision? Decision = null, string? Confirmation = null);

// Project → Detail → AIT permissions: a standing permission added by hand (a command, or a pattern "npm install *").
public record AddApprovalRequest(ApprovalKind Kind, string Target, bool ConfirmAll = false);
