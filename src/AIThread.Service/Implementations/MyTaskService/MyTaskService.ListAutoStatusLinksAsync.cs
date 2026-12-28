using System.Text.Json;
using AIThread.Common.DTOs;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskService
{
    public async Task<IReadOnlyList<(Guid Id, Guid ThreadId, MyTaskStatus Status)>> ListAutoStatusLinksAsync(
        CancellationToken cancellationToken)
    {
        var links = new List<(Guid, Guid, MyTaskStatus)>();
        if (!Directory.Exists(TasksRoot)) return links;

        foreach (var directory in Directory.EnumerateDirectories(TasksRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(directory);
            if (!Guid.TryParseExact(name, "N", out var id) || name != id.ToString("N")) continue;

            try
            {
                // Don't materialize message text, attachments, analysis or history for background reconciliation.
                var data = await ReadTaskDataAsync<StatusData>(id, cancellationToken);
                if (data is { AutoStatus: true, ThreadId: { } threadId } && data.Id == id)
                    links.Add((id, threadId, data.Status));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger?.LogWarning("Skipping an unreadable My Tasks entry during status sync ({ErrorType}).", ex.GetType().Name);
            }
        }
        return links;
    }
}
