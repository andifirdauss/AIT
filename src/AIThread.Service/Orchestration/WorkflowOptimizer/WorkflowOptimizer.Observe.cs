using AIThread.Common.DTOs;
using AIThread.Common.Enums;

namespace AIThread.Service.Orchestration;

public sealed partial class WorkflowOptimizer
{
    public void Observe(ThreadBenchmarkDto sample, int maximum)
    {
        if (sample.Workflow is not { Steps: { Count: > 0 } steps } workflow || !steps.Any(s => s.Model is not null)) return;
        var row = new Sample(steps.Any(s => s.Pressure), sample.FirstPass,
            sample.FixRounds > 0 || sample.Usage.Any(u => u.Role == NodeRole.Executor && u.Corrections > 0));
        lock (_gate)
        {
            if (workflow.SlotLimit != Limit(maximum)) return;
            var next = State with { Samples = [row, .. State.Samples.Take(23)] };
            if (next.Policy.Mode == "auto")
            {
                _state = next;
                var evidence = Report(maximum);
                if (evidence.SuggestedLimit is int limit)
                {
                    Change(next.Policy, limit, evidence.Reason, evidence, false);
                    return;
                }
            }
            Store(next, false);
        }
    }
}
