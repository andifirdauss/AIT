namespace AIThread.Common.DTOs;

public sealed record HubReportRequest(string Module, string Summary, string[]? Files = null, string[]? Keywords = null,
    string? Tests = null, bool Business = false, string? Commit = null, Guid? ChangeId = null);

public sealed record HubReportDto(Guid Id, string Module, string Summary, string[] Files, string[] Keywords,
    string? Tests, bool Business, string? Commit, Guid? ChangeId, string Source, DateTime CreatedAt,
    string Status, bool CodeVerified, bool Committed, bool TestVerified);

public sealed record HubChangeDto(Guid Id, string[] Files, string? Commit, DateTime CreatedAt, bool Reminded = false);

public sealed record HubProjectDto(Guid ProjectId, string ProjectName, bool Enabled, bool Cursor, bool Claude, bool Files,
    bool Notifications, string[] Warnings, HubChangeDto[] Changes, HubReportDto[] Reports, DateTime? LastActivityAt, string? LastActivity,
    bool Codex, bool CursorLinked, bool ClaudeLinked, bool CodexLinked, bool FilesReady,
    int DesktopBudgetTokens, int FileBudgetChars, bool AutoRefresh, DateTime? LastPreparedAt, bool Antigravity, bool AntigravityLinked,
    string[] KnowledgeClientsLinked);

public sealed record HubEnableRequest(bool Cursor = false, bool Claude = false, bool Files = false, bool Notifications = true, bool Codex = false,
    int DesktopBudgetTokens = 12000, int FileBudgetChars = 120000, bool AutoRefresh = true, bool Antigravity = false, string[]? CliKnowledge = null);
public sealed record HubPreviewDto(string[] Files, string[] Settings, bool BackupAvailable, bool CanTest, string[] Warnings);
public sealed record HubConnectionTestDto(bool Success, string[] Warnings);
public sealed record HubSettingsRequest(bool Enabled, HubEnableRequest Options, bool PreserveClients = false);
public sealed record HubSettingsDto(bool Enabled, HubEnableRequest Options, bool LegacyEnabled);
public sealed record HubNoticeDto(Guid ProjectId, string ProjectName, string Kind, string Text);

public enum HubActivityKind { File, Commit, Report, Refresh, Reminder, Request }
public sealed record HubActivityDto(Guid Id, Guid ProjectId, HubActivityKind Kind, string Source, string Text, DateTime At);
public sealed record HubRequestDiagnosticDto(string Client, string Operation, long Count, DateTime FirstAt, DateTime LastAt, long TotalMilliseconds);
public sealed record HubProjectSummaryDto(Guid ProjectId, int Changes, int UnreportedChanges, int Reports, int PendingReports, int Commits, DateTime? LastActivityAt, string? LastActivity, string[] Files, string[] CommitsList, HubReportDto[] RecentReports);
public sealed record HubInboxItemDto(Guid ProjectId, string ProjectName, HubReportDto Report);
public sealed record HubInboxDto(HubInboxItemDto[] Items, int PendingCount, DateTime GeneratedAt);
public sealed record HubTimelineDto(Guid ProjectId, HubActivityDto[] Items, int Total);
public sealed record HubDiagnosticsDto(Guid ProjectId, HubRequestDiagnosticDto[] Requests, DateTime GeneratedAt);
