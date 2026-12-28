using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskService
{
    public async Task<bool> ApplyAutoStatusAsync(Guid id, Guid threadId, MyTaskStatus status, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(status))
            throw Validation("InvalidStatus", "Status tidak valid.", "Invalid status.");

        var changed = false;
        await MutateTaskAsync(id, task =>
        {
            // The thread may have been replaced or a manual status chosen since the worker read it.
            if (!task.AutoStatus || task.ThreadId != threadId || task.Status == status) return task;
            changed = true;
            return WithStatus(task, status, autoStatus: true);
        }, cancellationToken);
        return changed;
    }
}
