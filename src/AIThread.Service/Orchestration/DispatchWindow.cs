using System.Diagnostics;

namespace AIThread.Service.Orchestration;

// Additive increase / multiplicative decrease. Never revoke slots from already running work.
internal sealed class DispatchWindow
{
    private readonly int _maximum;
    private int _clean;
    public bool Adaptive { get; }
    public int Limit { get; private set; }

    public DispatchWindow(int maximum, bool adaptive)
    {
        Limit = _maximum = maximum;
        Adaptive = adaptive;
    }

    public void Observe(bool pressure, bool success)
    {
        if (!Adaptive) return;
        if (pressure) Limit = Math.Max(1, Limit / 2);
        if (pressure || !success) _clean = 0;
        else if (Limit < _maximum && ++_clean >= Math.Max(2, Limit))
        {
            Limit++;
            _clean = 0;
        }
    }
}

// Shared through the async flow of one executor only, never shared between parallel tasks.
internal sealed class DispatchTiming : IDisposable
{
    private static readonly AsyncLocal<DispatchTiming?> Active = new();
    private readonly DispatchTiming? _previous = Active.Value;
    public static DispatchTiming? Current => Active.Value;
    public long NodeMs, BackendMs, ModelMs, ApplyMs;
    public bool Pressure;

    public DispatchTiming() => Active.Value = this;
    public void Dispose() => Active.Value = _previous;
    public static long Elapsed(long start) => (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;

    public static bool HighLoad()
    {
        var info = GC.GetGCMemoryInfo();
        return info.HighMemoryLoadThresholdBytes > 0 && info.MemoryLoadBytes >= info.HighMemoryLoadThresholdBytes
            || ThreadPool.PendingWorkItemCount > 2 * Environment.ProcessorCount && ThreadPool.ThreadCount >= Environment.ProcessorCount;
    }
}
