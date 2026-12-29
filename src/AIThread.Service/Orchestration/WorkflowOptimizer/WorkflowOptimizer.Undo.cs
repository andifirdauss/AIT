using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class WorkflowOptimizer
{
    public WorkflowOptimizerDto Undo(int maximum)
    {
        lock (_gate)
        {
            var last = State.History.FirstOrDefault();
            if (last is null || last.Reason == "undo")
                throw new AppValidationException(Lang.T("Tidak ada perubahan untuk dibatalkan.", "No change to undo."));
            Change(last.Before, last.PreviousLimit, "undo", Report(maximum), true);
            return Report(maximum);
        }
    }
}
