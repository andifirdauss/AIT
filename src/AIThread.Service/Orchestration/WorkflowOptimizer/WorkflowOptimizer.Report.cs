using AIThread.Common.DTOs;

namespace AIThread.Service.Orchestration;

public sealed partial class WorkflowOptimizer
{
    public WorkflowOptimizerDto Report(int maximum)
    {
        lock (_gate)
        {
            var s = State;
            var n = s.Samples.Length;
            var pressured = s.Samples.Count(r => r.Pressure);
            var corrections = s.Samples.Count(r => r.Corrected);
            var inspected = s.Samples.Count(r => r.Passed.HasValue);
            var passed = s.Samples.Count(r => r.Passed == true);
            var limit = Limit(maximum);
            var cap = Math.Min(maximum, s.Policy.Ceiling);
            var last = s.History.FirstOrDefault();
            var reason = s.Policy.Mode == "observe" ? "observe" : n < 6 ? "sparse" : "stable";
            int? suggestion = null;
            if (s.Policy.Mode != "observe" && n >= 6)
            {
                if (last is { Reason: "pressure" or "recover", PassRate: { } rate, PreviousLimit: { } previous } && inspected >= 4
                    && passed / (double)inspected + .15 < rate && Math.Min(previous, cap) != limit)
                    (reason, suggestion) = ("regression", Math.Min(previous, cap));
                else if (pressured * 3 >= n && limit > 1) (reason, suggestion) = ("pressure", Math.Min(cap, limit - 1));
                else if (pressured == 0 && inspected >= 4 && passed == inspected && corrections == 0 && limit < cap)
                    (reason, suggestion) = ("recover", limit + 1);
                else if (corrections * 3 >= n) reason = "corrections";
            }
            return new(s.Policy, limit, maximum, n, pressured, inspected, passed, corrections, suggestion, reason, s.History);
        }
    }
}
