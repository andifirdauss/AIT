using System.Diagnostics;
using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class SidebarActivity
{
    public void RecordLog()
    {
        // One signal per burst window. Never send the log message to the sidebar.
        var now = Stopwatch.GetTimestamp();
        var next = Volatile.Read(ref _nextLogSignal);
        if (now < next || Interlocked.CompareExchange(ref _nextLogSignal, now + Stopwatch.Frequency, next) != next) return;
        events.Publish(AppEvent.Create(AppEventTypes.SidebarLog, null));
    }
}
