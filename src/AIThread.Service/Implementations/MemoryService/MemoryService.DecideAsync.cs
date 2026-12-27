using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    public async Task DecideAsync(Guid id, SmartMemoryDecision decision, CancellationToken cancellationToken)
    {
        if (decision.Action is not ("confirm" or "retire"))
            throw new AppValidationException(Lang.T("Keputusan tidak valid.", "Invalid decision."));
        var scope = (await LocalProjectsAsync(cancellationToken)).Find(decision.ProjectId)
            ?? throw new AppValidationException(Lang.T("Project tidak ditemukan.", "Project not found."));
        await using var db = await longStore.CreateAsync(cancellationToken);
        var row = await WhereVisible(db.LongMemories.AsNoTracking(), scope, includeKnowledge: false)
            .SingleOrDefaultAsync(m => m.Id == id && m.Type == MemoryType.Project, cancellationToken)
            ?? throw new AppValidationException(Lang.T("Memory tidak ditemukan di project ini.", "Memory not found in this project."));
        await _reviews.SaveAsync(row, scope.Key, scope.Id, decision.Version, decision.Action == "retire", cancellationToken);
        Publish("reviewed", id);
    }
}
