using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class SidebarActivity(IEventBus events) : ISidebarActivity
{
    private static readonly SidebarArea[] Areas = Enum.GetValues<SidebarArea>().Where(area => area != SidebarArea.None).ToArray();
    private static readonly string[] Keys = Areas.Select(area => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(area.ToString())).ToArray();
    private readonly object _gate = new();
    private readonly int[] _counts = new int[Areas.Length];
    private IReadOnlyList<string> _snapshot = [];
    private long _nextLogSignal = long.MinValue;

    private sealed class Lease(SidebarActivity owner, SidebarArea areas) : IDisposable
    {
        private SidebarActivity? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Change(areas, -1);
    }
}
