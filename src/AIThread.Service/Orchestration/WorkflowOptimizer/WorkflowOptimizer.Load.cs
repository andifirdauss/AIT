using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class WorkflowOptimizer
{
    private Document Load()
    {
        try
        {
            if (File.Exists(_file) && JsonSerializer.Deserialize<Document>(File.ReadAllText(_file)) is
                { Policy: { Mode: "auto" or "observe" or "recommend", Ceiling: >= 1 and <= 64 }, Samples: not null, History: not null } doc)
                return doc;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Unable to load workflow optimizer; observing only");
        }
        return new(new(), null, [], []);
    }
}
