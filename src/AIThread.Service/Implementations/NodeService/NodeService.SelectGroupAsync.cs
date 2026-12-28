using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public async Task<bool> SelectGroupAsync(Guid? id, CancellationToken cancellationToken = default)
    {
        using var lease = await LockConfigurationAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var config = await db.SystemSettings.SingleOrDefaultAsync(s => s.Id == SystemSetting.SingletonId, cancellationToken);
        if (config?.ActiveNodeGroupId == id) return true;
        string? name = null;
        if (id.HasValue)
        {
            var group = await db.NodeGroups.AsNoTracking().Include(g => g.Members).Include(g => g.Skills).AsSplitQuery()
                .SingleOrDefaultAsync(g => g.Id == id, cancellationToken);
            if (group is null) return false;
            await ValidateMembersAsync(db, group.Members.Select(m => m.NodeId).ToHashSet(),
                group.Skills.Select(s => s.SkillId).ToArray(), true, cancellationToken);
            name = group.Name;
        }
        if (config is null)
        {
            config = new SystemSetting { Id = SystemSetting.SingletonId };
            db.SystemSettings.Add(config);
        }
        config.ActiveNodeGroupId = id;
        config.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        eventBus.Publish(AppEvent.Create(AppEventTypes.NodeChanged, new { id, action = "group.selected" }));
        activityLog.Info("node", name is null ? Lang.T("Mode node manual diaktifkan.", "Manual node mode enabled.")
            : Lang.T($"Grup node '{name}' diaktifkan.", $"Node group '{name}' activated."));
        return true;
    }
}
