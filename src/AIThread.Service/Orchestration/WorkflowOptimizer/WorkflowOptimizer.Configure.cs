using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class WorkflowOptimizer
{
    public WorkflowOptimizerDto Configure(WorkflowPolicyRequest request, int maximum)
    {
        if (request.Mode is not ("observe" or "recommend" or "auto") || request.Ceiling < 1 || request.Ceiling > maximum)
            throw new AppValidationException(Lang.T("Pilih mode dan batas slot yang valid.", "Choose a valid mode and slot ceiling."));
        if (request.Mode == "auto" && !request.Confirm)
            throw new AppValidationException(Lang.T("Setujui penyesuaian otomatis terlebih dahulu.", "Confirm automatic adjustments first."));
        lock (_gate)
        {
            var policy = new WorkflowPolicyDto(request.Mode, request.Ceiling);
            if (policy != State.Policy) Change(policy, request.Mode == "auto" ? request.Ceiling : null, "manual", Report(maximum), true);
            return Report(maximum);
        }
    }
}
