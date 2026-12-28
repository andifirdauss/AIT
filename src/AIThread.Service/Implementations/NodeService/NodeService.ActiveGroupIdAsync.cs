using AIThread.Common.Entities;
using AIThread.Data.Context;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    private static Task<Guid?> ActiveGroupIdAsync(AIThreadDbContext db, CancellationToken cancellationToken) =>
        db.SystemSettings.Where(s => s.Id == SystemSetting.SingletonId).Select(s => s.ActiveNodeGroupId).FirstOrDefaultAsync(cancellationToken);
}
