using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class SidebarActivity(IEventBus events, TimeProvider? clock = null) : ISidebarActivity
{
    private static readonly SidebarArea[] Areas = Enum.GetValues<SidebarArea>().Where(area => area != SidebarArea.None).ToArray();
    private static readonly string[] Keys = Areas.Select(area => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(area.ToString())).ToArray();
    private readonly object _gate = new();
    private readonly int[] _counts = new int[Areas.Length];
    private static readonly TimeSpan Retention = TimeSpan.FromMinutes(1);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<long, SidebarWork> _active = new();
    private readonly Queue<SidebarWork> _ended = new();
    private long _nextId;
    private IReadOnlyList<string> _snapshot = [];
    private long _nextLogSignal = long.MinValue;

    private sealed class Lease(SidebarActivity owner, SidebarArea areas, long id, SidebarOperation operation) : IDisposable
    {
        private SidebarActivity? _owner = owner;

        public void Dispose()
        {
            var tracker = Interlocked.Exchange(ref _owner, null);
            if (tracker is null) return;
            lock (tracker._gate)
                tracker.Change(areas, -1, id, operation);
        }
    }
}
