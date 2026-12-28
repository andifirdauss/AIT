using AIThread.Common.DTOs;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public async Task<NodeDto?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var lease = await LockConfigurationAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var node = await WithDetails(db.Nodes.AsNoTracking()).FirstOrDefaultAsync(n => n.Id == id, cancellationToken);
        return node is null ? null : ToDto(node, await FallbackNamesAsync(db, node, cancellationToken), await ReadSelectionAsync(db, cancellationToken));
    }
}
