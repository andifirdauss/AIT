using System.Diagnostics;

namespace AIThread.Service.Workspace;

// One lookup, never shared between parallel planner tool calls. Null means the phase did not run.
internal sealed class CodeLookupTiming
{
    public TimeSpan? Queue;
    public TimeSpan? LoadQueue;
    public TimeSpan? Load;
    public TimeSpan? Refresh;
    public TimeSpan? SymbolSearch;
    public TimeSpan? Fallback;
    public int LoadAttempts;
    public int CacheEvictions;
    public int CacheHits;
    public bool SemanticAttempted;
    public bool SemanticTimedOut;

    public static void Add(ref TimeSpan? phase, long start) =>
        phase = phase.GetValueOrDefault() + Stopwatch.GetElapsedTime(start);
}
