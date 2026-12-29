using AIThread.Common.DTOs;

namespace AIThread.Service.Orchestration;

public sealed partial class WorkflowOptimizer
{
    private void Change(WorkflowPolicyDto policy, int? limit, string reason, WorkflowOptimizerDto evidence, bool requested)
    {
        var entry = new WorkflowChangeDto(time.GetUtcNow().UtcDateTime, reason, State.Policy, State.Limit,
            policy, limit, evidence.Samples, evidence.Checked == 0 ? null : (double)evidence.Passed / evidence.Checked);
        Store(new Document(policy, limit, requested ? State.Samples : [], [entry, .. State.History.Take(19)]), requested);
    }
}
