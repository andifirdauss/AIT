using AIThread.Common.DTOs;
using AIThread.Service.Memory;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    // Jangan menimpa konten lama atau menerbitkan potongan modul yang masih dalam tinjauan.
    private async Task<Checkpoint> AutoReviewAsync(RepoProject project, Checkpoint state, ScanSlot slot, CancellationToken ct)
    {
        if (state.Draft == null || policies?.Get(project.Id) is not { Mode: "automatic", UseReviewer: true } policy
            || !state.Findings!.Any(f => f.State == "pending" && f.Verified)) return state;
        var facts = (await TechnicalMemory.ReadAsync(project.Id, project.Key, project.RootPath, policies, ct, _stateDirectory))
            .ToLookup(f => (f.File, f.Line));
        if (facts.Count == 0) return state;
        var binding = memory.BindingId;
        await using var db = await memory.CreateAsync(ct);
        var occupied = (await db.LongMemories.Where(m => m.ProjectKey == project.Key && m.Module != null)
            .Select(m => m.Module!).Distinct().ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        await using (var wiki = await business.CreateAsync(ct))
            occupied.UnionWith(await wiki.BusinessPages.Where(p => p.ProjectKey == project.Key).Select(p => p.Module).Distinct().ToListAsync(ct));
        var decisions = state.Findings!.Select(f =>
        {
            if (f.State != "pending" || !f.Verified || f.Removal) return f;
            if (occupied.Contains(f.Module) || memory.SyncConflicts > 0 || memory.HasReplica && !memory.RemoteConnected)
                return f with { Reason = "conflict" };
            if (!IsReadCapability(f, facts[(f.File, f.Line)])) return f with { Reason = "business" };
            return f with { State = "approve", Reason = "automatic" };
        }).ToArray();
        var next = state with { Findings = decisions };
        await slot.StateLock.WaitAsync(ct);
        try
        {
            if ((await ReadStateAsync(project, ct)).Draft != state.Draft || policies.Get(project.Id) != policy
                || await GetProjectAsync(project.Id, ct) != project || binding != memory.BindingId) return state;
            if (decisions.Any(f => f.Reason == "automatic") && decisions.All(f => f.State is "approve" or "reject"))
            {
                var plan = await PreviewAsync(project, next, db, ct);
                if (plan.Dto.Stale || plan.Dto.ObserveOnly || policies.Get(project.Id) != policy || binding != memory.BindingId) return state;
                // A reused human decision is not permission to rewrite an existing module.
                var automatic = decisions.Where(f => f.Reason == "automatic").Select(f => f.Id).ToHashSet();
                var fresh = plan.Changes.Where(c => c.Preview.Findings.Any(f => automatic.Contains(f.Id))).ToList();
                if (fresh.Any(c => c.Row != null || c.Page != null || c.Preview.Removal)) return state;
                await SaveAsync(project, state.Ref!, plan with { Changes = fresh }, db, ct);
                next = next with { Draft = null, Deep = state.Draft.Deep ? state.Deep! with { Published = true } : state.Deep };
            }
            await WriteStateAsync(project.Id, next, ct);
            if (next.Draft == null) await ShareAsync(project, next, state.Draft, binding, ct);
            return next;
        }
        finally { slot.StateLock.Release(); }
    }
}
