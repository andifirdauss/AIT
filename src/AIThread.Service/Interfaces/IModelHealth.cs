using AIThread.Common.DTOs;
using AIThread.Service.Models;

namespace AIThread.Service.Interfaces;

public interface IModelHealth
{
    ModelHealthDto Get(string model);
    IReadOnlyDictionary<string, ModelHealthDto> Snapshot();
    bool IsBlocked(string model);
    void ThrowIfBlocked(string model);
    Task<ChatCompletionResult> ExecuteAsync(string model, bool test, Func<Task<ChatCompletionResult>> send, CancellationToken cancellationToken);
    void RouterChanged();
}
