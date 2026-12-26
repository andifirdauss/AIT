using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class ModelHealth
{
    public IReadOnlyDictionary<string, ModelHealthDto> Snapshot()
    {
        lock (_gate) return _models.Keys.ToDictionary(model => model, Get, StringComparer.OrdinalIgnoreCase);
    }
}
