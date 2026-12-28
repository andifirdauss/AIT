using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public interface IMyTaskService
{
    Task<IReadOnlyList<MyTaskDto>> ListAsync(MyTaskQuery? query = null, CancellationToken cancellationToken = default);

    /// <summary>Returns null when the task is missing.</summary>
    Task<MyTaskDto?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<int> CountOpenAsync(CancellationToken cancellationToken = default);

    /// <summary>Input attachment streams remain caller-owned.</summary>
    Task<MyTaskDto> CreateAsync(MyTaskCreateRequest request, IReadOnlyList<MyTaskAttachmentInput>? attachments = null, CancellationToken cancellationToken = default);

    /// <summary>Returns null when the task is missing.</summary>
    Task<MyTaskDto?> UpdateStatusAsync(Guid id, MyTaskStatus status, CancellationToken cancellationToken = default);

    /// <summary>Changes whenever the set of opted-in task/thread pairs changes.</summary>
    long AutoStatusRevision { get; }

    Task<IReadOnlyList<(Guid Id, Guid ThreadId, MyTaskStatus Status)>> ListAutoStatusLinksAsync(CancellationToken cancellationToken);

    /// <summary>Returns true only if the task still follows this thread and a status change was persisted.</summary>
    Task<bool> ApplyAutoStatusAsync(Guid id, Guid threadId, MyTaskStatus status, CancellationToken cancellationToken = default);

    /// <summary>Returns null when the task is missing.</summary>
    Task<MyTaskDto?> UpdateMetadataAsync(Guid id, MyTaskMetadataPatch patch, CancellationToken cancellationToken = default);

    Task<MyTaskDto?> SaveAnalysisAsync(Guid id, MyTaskAnalysisState state, MyTaskSuggestions? suggestions, CancellationToken cancellationToken);

    /// <summary>Returns null when the task or attachment is missing. The returned content stream is caller-owned.</summary>
    Task<MyTaskAttachmentDownload?> OpenAttachmentAsync(Guid id, Guid attachmentId, CancellationToken cancellationToken = default);

    /// <summary>Exports one task when id is provided, or all tasks when id is null. Missing explicit IDs return false without touching destination. The destination stream is caller-owned. ZIP entries use &lt;taskId:N&gt;/task.json and &lt;taskId:N&gt;/attachments/&lt;attachmentId:N&gt; paths.</summary>
    Task<bool> ExportAsync(Stream destination, Guid? id = null, CancellationToken cancellationToken = default);
}
