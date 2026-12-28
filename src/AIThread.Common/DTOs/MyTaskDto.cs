namespace AIThread.Common.DTOs;

public enum MyTaskStatus
{
    New = 0,
    InProgress = 1,
    Waiting = 2,
    Done = 3
}

public sealed record MyTaskDto(
    Guid Id,
    string Message,
    string Title,
    MyTaskStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string? FollowUpNotes,
    string? SourceUrl,
    Guid? ThreadId,
    MyTaskClassification? Classification,
    IReadOnlyList<MyTaskAttachmentDto> Attachments,
    MyTaskSuggestions? Suggestions,
    MyTaskAnalysisState AnalysisState = MyTaskAnalysisState.NotRequested,
    IReadOnlyList<Guid>? PreviousThreadIds = null,
    bool AutoStatus = false);

public enum MyTaskAnalysisState
{
    NotRequested,
    Queued,
    Running,
    Completed,
    Unavailable,
    Failed
}

public sealed record MyTaskClassification(
    string RepositoryKey,
    string? ProjectSubpath = null,
    Guid? ProjectId = null);

/// <summary>Suggestions are persisted separately and never become authoritative implicitly.</summary>
public sealed record MyTaskSuggestions(
    string? Title = null,
    MyTaskClassification? Classification = null,
    string? FollowUpNotes = null,
    DateOnly? DueDate = null);

public sealed record MyTaskAttachmentDto(
    Guid Id,
    int Slot,
    string FileName,
    string? ContentType,
    long SizeBytes);

/// <summary>Content is caller-owned and read from its current position. Slot is stable, starts at 1, unique per task, and may have gaps.</summary>
public sealed record MyTaskAttachmentInput(
    int Slot,
    string FileName,
    string? ContentType,
    Stream Content);

/// <summary>Returned content stream is caller-owned.</summary>
public sealed record MyTaskAttachmentDownload(
    MyTaskAttachmentDto Attachment,
    Stream Content);

public sealed record MyTaskCreateRequest(
    string Message,
    string? Title = null,
    MyTaskClassification? Classification = null,
    string? FollowUpNotes = null,
    string? SourceUrl = null,
    Guid? ThreadId = null);

public sealed record MyTaskQuery(
    string? Search = null,
    MyTaskStatus? Status = null,
    string? RepositoryKey = null,
    string? ProjectSubpath = null,
    Guid? ProjectId = null,
    bool UnclassifiedOnly = false,
    bool RepositoryOnly = false);

/// <summary>A present wrapper changes the field; absence leaves it untouched. Wrapped null clears it.</summary>
public sealed record MyTaskChange<T>(T Value);

/// <summary>Absent wrappers leave fields untouched; wrapped null clears, or resets the title to fallback.</summary>
public sealed record MyTaskMetadataPatch(
    MyTaskChange<string?>? Title = null,
    MyTaskChange<MyTaskClassification?>? Classification = null,
    MyTaskChange<string?>? FollowUpNotes = null,
    MyTaskChange<string?>? SourceUrl = null,
    MyTaskChange<Guid?>? ThreadId = null,
    MyTaskChange<bool>? AutoStatus = null);

public sealed class MyTaskValidationException : ArgumentException
{
    public MyTaskValidationException(string code, string messageId, string messageEn)
        : base($"{messageId} {messageEn}")
    {
        Code = code;
        MessageId = messageId;
        MessageEn = messageEn;
    }

    public string Code { get; }

    public string MessageId { get; }

    public string MessageEn { get; }
}
