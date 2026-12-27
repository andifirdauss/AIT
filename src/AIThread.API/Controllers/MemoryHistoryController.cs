using System.Data;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/memory/long/{id:guid}/history")]
public sealed class MemoryHistoryController(LongMemoryStore store, IDbContextFactory<AIThreadDbContext> factory,
    IEventBus events) : ControllerBase
{
    private const int PageSize = 10;
    private static string Missing => Lang.T("Versi memory tidak ditemukan dalam cakupan ini.", "Memory version not found in this scope.");
    private static string Changed => Lang.T("Memory atau penyimpanan berubah. Muat ulang riwayat sebelum memulihkan.",
        "The memory or store changed. Reload history before restoring.");

    // Do not accept a project key from the client. Only a registered clone can open its keyed memory.
    private async Task<LongMemory?> FindAsync(ILongMemoryDb db, Guid id, Guid? projectId, bool knowledge, CancellationToken ct)
    {
        if (knowledge == projectId.HasValue) return null;
        var memory = await db.LongMemories.SingleOrDefaultAsync(m => m.Id == id, ct);
        if (memory is null) return null;
        if (knowledge) return memory.Type == MemoryType.Knowledge && memory.ProjectId is null && memory.ProjectKey is null ? memory : null;
        if (memory.Type != MemoryType.Project || string.IsNullOrWhiteSpace(memory.ProjectKey)) return null;
        await using var main = await factory.CreateDbContextAsync(ct);
        var key = await main.Projects.Where(p => p.Id == projectId).Select(p => p.ProjectKey).SingleOrDefaultAsync(ct);
        return key == memory.ProjectKey ? memory : null;
    }

    private static Task<int> LatestAsync(ILongMemoryDb db, Guid id, CancellationToken ct) => db.LongMemoryHistories
        .Where(h => h.MemoryId == id).Select(h => h.Version).OrderByDescending(v => v).FirstOrDefaultAsync(ct);

    [HttpGet]
    public async Task<ActionResult<ApiResponse<MemoryHistoryPage>>> Get(Guid id, [FromQuery] Guid? projectId,
        [FromQuery] bool knowledge, [FromQuery] int? before, CancellationToken ct)
    {
        var binding = store.BindingId;
        await using var db = await store.CreateAsync(ct);
        var row = await FindAsync(db, id, projectId, knowledge, ct);
        if (row is null) return NotFound(ApiResponse<MemoryHistoryPage>.Fail(Missing));
        var version = await LatestAsync(db, id, ct);
        var query = db.LongMemoryHistories.AsNoTracking().Where(h => h.MemoryId == id && h.ProjectKey == row.ProjectKey);
        if (before.HasValue) query = query.Where(h => h.Version < before.Value);
        var revisions = await query.OrderByDescending(h => h.Version).Take(PageSize + 1).ToListAsync(ct);
        var current = MemoryHistoryCapture.Preview(row);
        var items = new List<MemoryHistoryDto>();
        foreach (var revision in revisions.Take(PageSize))
        {
            if (MemoryHistoryCapture.Read(revision, row) is not { } value) continue;
            items.Add(new(revision.Id, revision.Version, revision.CreatedAt, value, MemoryHistoryCapture.CanRestore(current, value)));
        }
        if (binding != store.BindingId) return Conflict(ApiResponse<MemoryHistoryPage>.Fail(Changed));
        return ApiResponse<MemoryHistoryPage>.Ok(new(id, MemoryHistoryCapture.CurrentHash(row, binding, version), current,
            items, revisions.Count > PageSize ? revisions[PageSize - 1].Version : null));
    }

    [HttpPost("{revisionId:guid}/restore")]
    public async Task<ActionResult<ApiResponse<bool>>> Restore(Guid id, Guid revisionId, MemoryHistoryRestoreRequest request, CancellationToken ct)
    {
        var binding = store.BindingId;
        await using var db = await store.CreateAsync(ct);
        var context = (DbContext)db;
        var strategy = context.Database.CreateExecutionStrategy();
        async Task<ActionResult<ApiResponse<bool>>> ApplyAsync()
        {
            context.ChangeTracker.Clear();
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var row = await FindAsync(db, id, request.ProjectId, request.Knowledge, ct);
            if (row is null) return NotFound(ApiResponse<bool>.Fail(Missing));
            var version = await LatestAsync(db, id, ct);
            if (request.ExpectedHash != MemoryHistoryCapture.CurrentHash(row, binding, version))
                return Conflict(ApiResponse<bool>.Fail(Changed));
            var revision = await db.LongMemoryHistories.AsNoTracking().SingleOrDefaultAsync(h =>
                h.Id == revisionId && h.MemoryId == id && h.ProjectKey == row.ProjectKey, ct);
            if (revision is null || MemoryHistoryCapture.Read(revision, row) is not { } content)
                return NotFound(ApiResponse<bool>.Fail(Missing));
            if (!MemoryHistoryCapture.CanRestore(MemoryHistoryCapture.Preview(row), content))
                return Conflict(ApiResponse<bool>.Fail(Lang.T("Versi ini sama atau hanya dapat dibaca.", "This version is identical or read-only.")));
            MemoryHistoryCapture.Restore(row, content);
            await db.SaveChangesAsync(ct);
            if (store.BindingId != binding) return Conflict(ApiResponse<bool>.Fail(Changed));
            await transaction.CommitAsync(ct);
            return ApiResponse<bool>.Ok(true);
        }

        try
        {
            var response = await strategy.ExecuteAsync(ApplyAsync);
            if (response.Value?.Success == true)
                events.Publish(AppEvent.Create(AppEventTypes.MemoryChanged, new { id, action = "restored" }));
            return response;
        }
        catch (DbUpdateConcurrencyException) { return Conflict(ApiResponse<bool>.Fail(Changed)); }
    }
}
