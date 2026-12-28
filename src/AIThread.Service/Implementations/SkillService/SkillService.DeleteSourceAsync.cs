using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Skills;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class SkillService
{
    public async Task<bool> DeleteSourceAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var source = await db.SkillSources.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (source is null) return false;

        var attached = await db.NodeSkills.CountAsync(ns => ns.Skill!.SkillSourceId == id, cancellationToken);
        var shared = await db.NodeGroupSkills.CountAsync(gs => gs.Skill!.SkillSourceId == id, cancellationToken);
        db.SkillSources.Remove(source);
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            SkillPaths.DeleteDirectory(paths.SourceDir(id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Folder of skill source {SourceId} could not be deleted", id);
        }

        eventBus.Publish(AppEvent.Create(AppEventTypes.SkillChanged, new { sourceId = id, action = "deleted" }));
        if (attached + shared > 0) eventBus.Publish(AppEvent.Create(AppEventTypes.NodeChanged, new { action = "skills" }));
        activityLog.Info("skill", Lang.T($"Sumber skill {source.Name} dihapus. Lampiran dilepas: {attached} pada node, {shared} pada grup.",
            $"Skill source {source.Name} deleted. Attachments removed: {attached} on nodes, {shared} on groups."));
        return true;
    }
}
