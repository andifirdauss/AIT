using System.Data.Common;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    public async Task<ExecutorRoutingSnapshot> PrepareAsync(Guid? projectId, IReadOnlyList<AiNode> executors,
        RuntimeSettings settings, bool automaticScheduling, CancellationToken cancellationToken)
    {
        var scope = Scope(executors, settings);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(limit.Token);
            return await LoadAsync(db, projectId, executors, scope, false, automaticScheduling, limit.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is DbException or TimeoutException or OperationCanceledException)
        {
            logger.LogWarning(ex, "Executor routing unavailable for project {ProjectId}", projectId);
            activity.Warn("node", Lang.T("Riwayat Executor tidak tersedia. AIT memilih berdasarkan kapasitas.",
                "Executor history unavailable. AIT is choosing by capacity."), projectId: projectId);
            return new ExecutorRoutingSnapshot(ExecutorRoutingMode.Capacity, scope, []);
        }
    }
}
