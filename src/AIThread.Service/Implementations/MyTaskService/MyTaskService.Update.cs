using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskService
{
    private const int UpdateGateCount = 64;
    private static readonly SemaphoreSlim[] UpdateGates =
        Enumerable.Range(0, UpdateGateCount).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public Task<MyTaskDto?> UpdateStatusAsync(Guid id, MyTaskStatus status, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(status))
        {
            throw Validation("InvalidStatus", "Status tidak valid.", "Invalid status.");
        }

        return MutateTaskAsync(id, task =>
        {
            if (task.Status == status)
            {
                return task;
            }

            var now = _timeProvider.GetUtcNow();
            return task with
            {
                Status = status,
                CompletedAtUtc = status == MyTaskStatus.Done
                    ? task.Status == MyTaskStatus.Done ? task.CompletedAtUtc : now
                    : null,
                UpdatedAtUtc = now
            };
        }, cancellationToken);
    }

    public Task<MyTaskDto?> UpdateMetadataAsync(Guid id, MyTaskMetadataPatch patch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(patch);

        return MutateTaskAsync(id, task =>
        {
            var title = patch.Title is null
                ? task.Title
                : ResolveTitle(patch.Title.Value, task.Message);
            var classification = patch.Classification is null
                ? task.Classification
                : NormalizeClassification(patch.Classification.Value);
            var followUpNotes = patch.FollowUpNotes is null
                ? task.FollowUpNotes
                : patch.FollowUpNotes.Value;
            var sourceUrl = patch.SourceUrl is null
                ? task.SourceUrl
                : NormalizeSourceUrl(patch.SourceUrl.Value);
            var threadId = patch.ThreadId is null
                ? task.ThreadId
                : NormalizeThreadId(patch.ThreadId.Value);

            if (title == task.Title &&
                classification == task.Classification &&
                followUpNotes == task.FollowUpNotes &&
                sourceUrl == task.SourceUrl &&
                threadId == task.ThreadId)
            {
                return task;
            }

            return task with
            {
                Title = title,
                Classification = classification,
                FollowUpNotes = followUpNotes,
                SourceUrl = sourceUrl,
                ThreadId = threadId,
                PreviousThreadIds = threadId != task.ThreadId && task.ThreadId is { } previous
                    ? [..task.PreviousThreadIds ?? [], previous]
                    : task.PreviousThreadIds,
                UpdatedAtUtc = _timeProvider.GetUtcNow()
            };
        }, cancellationToken);
    }

    private async Task<MyTaskDto?> MutateTaskAsync(
        Guid id,
        Func<MyTaskDto, MyTaskDto> mutation,
        CancellationToken cancellationToken)
    {
        var gate = UpdateGates[(int)(unchecked((uint)id.GetHashCode()) % UpdateGateCount)];
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        string? temporaryPath = null;
        try
        {
            var current = await ReadTaskAsync(id, cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                return null;
            }

            var updated = mutation(current);
            if (ReferenceEquals(updated, current))
            {
                return current;
            }

            var taskPath = Path.Combine(TaskDirectory(id), "task.json");
            temporaryPath = Path.Combine(Path.GetDirectoryName(taskPath)!, $".{Guid.NewGuid():N}.tmp");
            await WriteTaskJsonAsync(temporaryPath, updated, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, taskPath, overwrite: true);
            temporaryPath = null;
            return updated;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                TryDeleteFile(temporaryPath);
            }

            gate.Release();
        }
    }
}
