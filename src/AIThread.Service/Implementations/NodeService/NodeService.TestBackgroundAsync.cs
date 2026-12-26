using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public async Task<NodeTestResultDto> TestBackgroundAsync(string task, CancellationToken cancellationToken = default)
    {
        var current = await settings.GetRuntimeAsync(cancellationToken);
        var model = task switch
        {
            "wiki" => current.BusinessMemoryModel,
            "skill" => current.SkillOrchestratorModel,
            _ => throw new AppValidationException(Lang.T("Pilih tugas wiki atau skill.", "Choose the wiki or skill task."))
        };
        if (string.IsNullOrWhiteSpace(model)) model = (await GetActiveAsync(NodeRole.Planner, cancellationToken)).FirstOrDefault()?.Model;
        if (model is null) throw new AppValidationException(Lang.T("Pilih model atau aktifkan Planner.", "Select a model or enable a Planner."));
        return await TestAsync(model, null, cancellationToken);
    }
}
