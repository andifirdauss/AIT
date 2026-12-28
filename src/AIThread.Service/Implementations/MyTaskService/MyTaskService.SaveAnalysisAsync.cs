using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskService
{
    public Task<MyTaskDto?> SaveAnalysisAsync(Guid id, MyTaskAnalysisState state, MyTaskSuggestions? suggestions, CancellationToken cancellationToken)
    {
        var normalized = suggestions is null ? null : suggestions with
        {
            Title = string.IsNullOrWhiteSpace(suggestions.Title) ? null : suggestions.Title.Trim(),
            Classification = NormalizeClassification(suggestions.Classification)
        };
        return MutateTaskAsync(id, task =>
        {
            var next = state == MyTaskAnalysisState.Completed ? normalized : task.Suggestions;
            return task.AnalysisState == state && task.Suggestions == next ? task : task with
            {
                Suggestions = next, AnalysisState = state, UpdatedAtUtc = _timeProvider.GetUtcNow()
            };
        }, cancellationToken);
    }
}
