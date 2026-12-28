using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public async Task<bool> DeleteGroupAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var lease = await LockConfigurationAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var group = await db.NodeGroups.SingleOrDefaultAsync(g => g.Id == id, cancellationToken);
        if (group is null) return false;
        if (await ActiveGroupIdAsync(db, cancellationToken) == id)
            throw new AppValidationException(Lang.T("Beralih ke grup lain atau mode manual sebelum menghapus grup aktif.",
                "Switch to another group or manual mode before deleting the active group."));
        db.NodeGroups.Remove(group);
        await db.SaveChangesAsync(cancellationToken);
        eventBus.Publish(AppEvent.Create(AppEventTypes.NodeChanged, new { id, action = "group.deleted" }));
        activityLog.Info("node", Lang.T($"Grup node '{group.Name}' dihapus.", $"Node group '{group.Name}' deleted."));
        return true;
    }
}
