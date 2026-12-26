using AIThread.Common.DTOs;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

// Process-local: a model (or combo) may be shared by roles and background work. An individual provider hidden
// behind a combo cannot be identified reliably. Never retain exception messages or provider responses.
public sealed partial class ModelHealth(TimeProvider clock, IEventBus? events = null, IActivityLogService? log = null) : IModelHealth
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _models = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ModelHealthDto Unknown = new("unknown", null, 0, null, null, null);
    private static readonly TimeSpan DefaultDelay = TimeSpan.FromMinutes(1);

    private sealed class Entry
    {
        public int Generation;
        public bool Probing;
        public ModelHealthDto Health = Unknown;
    }
}
