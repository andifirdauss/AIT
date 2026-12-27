using System.Text.Json;
using AIThread.Common.Entities;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    public async Task SaveAsync(string projectKey, string branch, string commit, string policy, string analyzer,
        IReadOnlyList<SharedFinding> findings, CancellationToken ct)
    {
        var binding = memory.BindingId;
        if (Scope(projectKey, policy, analyzer) is not { } scope || !ValidBranch(branch) || !IsObjectId(commit)) return;
        // Reject unsafe findings, not their approved siblings. Never turn a rejected batch into a retirement.
        var safe = findings.Where(f => ValidFinding(f, branch, commit)).Distinct().ToArray();
        if (safe.Length == 0 && findings.Count != 0) return;
        var payload = JsonSerializer.Serialize(safe);
        var branchKey = Hash(branch);
        await using var db = await memory.CreateCatalogAsync(ct);
        var latest = await db.SharedKnowledgeSnapshots.AsNoTracking().Where(s => s.Scope == scope)
            .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id)
            .Select(s => new { s.CreatedAt, Existing = s.BranchKey == branchKey && s.Commit == commit ? s.FindingsJson : null })
            .FirstOrDefaultAsync(ct);
        if (binding != memory.BindingId || latest?.Existing == payload) return;

        // Immutable publications can arrive out of order from independent offline writers.
        var now = clock.GetUtcNow().UtcDateTime;
        db.SharedKnowledgeSnapshots.Add(new SharedKnowledgeSnapshot
        {
            Scope = scope, Branch = branch, BranchKey = branchKey, Commit = commit, FindingsJson = payload,
            CreatedAt = latest is not null && latest.CreatedAt >= now ? latest.CreatedAt.AddMilliseconds(1) : now
        });
        await db.SaveChangesAsync(ct);
    }
}
