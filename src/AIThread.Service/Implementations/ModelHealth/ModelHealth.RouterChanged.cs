using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class ModelHealth
{
    public void RouterChanged()
    {
        lock (_gate)
        {
            foreach (var model in _models.Keys.Where(m => !m.StartsWith("cli:", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                _models[model].Generation++;
                _models.Remove(model);
                events?.Publish(AppEvent.Create(AppEventTypes.NodeHealth, new { model, health = Unknown }));
            }
        }
    }
}
