using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AIThread.Service.Orchestration;

// Machine-local dispatch policy. Never mutates the user's project settings, model choices or checks.
public sealed partial class WorkflowOptimizer(IOptions<ThreadArtifactStorage> storage, TimeProvider time, ILogger<WorkflowOptimizer> logger) : IWorkflowOptimizer
{
    private readonly Lock _gate = new();
    private readonly string _file = Path.Combine(storage.Value.Root, "workflow-policy.json");
    private Document? _state;
    private Document State => _state ??= Load();
    public bool Automatic { get { lock (_gate) return State.Policy.Mode == "auto"; } }
    private sealed record Sample(bool Pressure, bool? Passed, bool Corrected);
    private sealed record Document(WorkflowPolicyDto Policy, int? Limit, Sample[] Samples, WorkflowChangeDto[] History);
}
