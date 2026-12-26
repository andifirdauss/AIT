using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class ModelHealth
{
    public ModelHealthDto Get(string model)
    {
        lock (_gate)
        {
            if (!_models.TryGetValue(model, out var entry)) return Unknown;
            var health = entry.Health;
            if (entry.Probing) return health with { Status = "checking" };
            return health.RetryAt <= clock.GetUtcNow() ? health with { Status = "ready" } : health;
        }
    }
}
