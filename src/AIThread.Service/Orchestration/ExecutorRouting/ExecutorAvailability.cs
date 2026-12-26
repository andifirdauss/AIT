namespace AIThread.Service.Orchestration;

internal static class ExecutorAvailability
{
    // Unknown includes the first task after restarting AIT. A degraded model or one awaiting a probe
    // may still be used by the capacity policy, but never receives an adaptive preference.
    public static bool Ready(string status) => status is "healthy" or "unknown";
}
