using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public interface IWorkflowOptimizer
{
    bool Automatic { get; }
    int Limit(int maximum);
    WorkflowOptimizerDto Report(int maximum);
    WorkflowOptimizerDto Configure(WorkflowPolicyRequest request, int maximum);
    WorkflowOptimizerDto Undo(int maximum);
    void Observe(ThreadBenchmarkDto sample, int maximum);
}
