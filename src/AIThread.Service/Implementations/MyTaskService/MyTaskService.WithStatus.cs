using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskService
{
    private MyTaskDto WithStatus(MyTaskDto task, MyTaskStatus status, bool autoStatus)
    {
        if (task.Status == status && task.AutoStatus == autoStatus) return task;

        var now = _timeProvider.GetUtcNow();
        return task with
        {
            Status = status,
            AutoStatus = autoStatus,
            CompletedAtUtc = status == MyTaskStatus.Done ? task.CompletedAtUtc ?? now : null,
            UpdatedAtUtc = now
        };
    }
}
