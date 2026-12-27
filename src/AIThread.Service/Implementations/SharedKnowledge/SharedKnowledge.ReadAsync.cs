using System.Text.Json;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    public async Task<IReadOnlyList<SharedFinding>> ReadAsync(string projectKey, string branch, string? commit,
        string policy, string analyzer, CancellationToken ct)
    {
        if (Scope(projectKey, policy, analyzer) is not { } scope || (commit is not null && !IsObjectId(commit))
            || ((commit is not null || branch != "") && !ValidBranch(branch))) return [];

        var binding = memory.BindingId;
        await using var db = await memory.CreateCatalogAsync(ct);
        var branchKey = Hash(branch);
        var query = db.SharedKnowledgeSnapshots.AsNoTracking().Where(s => s.Scope == scope);
        if (commit is null && branch.Length != 0) query = query.Where(s => s.BranchKey == branchKey);
        // No checkout: never guess a different branch. If no branch is known, return the latest team snapshot.
        // With a checkout, exact commit outranks branch affinity. The caller verifies each path/blob locally.
        var row = await query.OrderByDescending(s => s.Commit == commit).ThenByDescending(s => s.BranchKey == branchKey)
            .ThenByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id).FirstOrDefaultAsync(ct);
        if (row is null || binding != memory.BindingId || row.Scope != scope || !ValidBranch(row.Branch)
            || row.BranchKey != Hash(row.Branch) || !IsObjectId(row.Commit)
            || (commit is null && branch.Length != 0 && row.Branch != branch)) return [];

        // A newer retirement, malformed row or unsafe payload must not revive an older publication.
        try
        {
            var facts = JsonSerializer.Deserialize<SharedFinding[]>(row.FindingsJson);
            return facts is not null && facts.All(f => ValidFinding(f, row.Branch, row.Commit)) ? facts : [];
        }
        catch (JsonException) { return []; }
    }
}
