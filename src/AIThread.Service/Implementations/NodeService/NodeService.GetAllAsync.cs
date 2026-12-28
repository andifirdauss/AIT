using AIThread.Common.DTOs;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public async Task<IReadOnlyList<NodeDto>> GetAllAsync(CancellationToken cancellationToken = default, bool manual = false)
    {
        using var lease = await LockConfigurationAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var selection = manual ? null : await ReadSelectionAsync(db, cancellationToken);
        var nodes = await WithDetails(db.Nodes.AsNoTracking()).ToListAsync(cancellationToken);
        var names = nodes.ToDictionary(n => n.Id, n => n.Name);
        return nodes.Select(n => ToDto(n, names, selection)).OrderBy(n => n.Role).ThenBy(n => n.Priority).ThenBy(n => n.Name).ToList();
    }
}
