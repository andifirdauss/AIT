using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public sealed record MyTaskAnalysisSettings(bool Automatic = false);

public interface IMyTaskAnalysis
{
    MyTaskAnalysisSettings Settings { get; }
    Task SaveSettingsAsync(MyTaskAnalysisSettings settings, CancellationToken cancellationToken);
    Task<MyTaskDto> QueueAsync(MyTaskDto task, IReadOnlyList<Guid> attachmentIds, CancellationToken cancellationToken, bool includeFollowUpNotes = false);
    MyTaskDto Current(MyTaskDto task);
    Task ProcessAsync(CancellationToken stoppingToken);
}
