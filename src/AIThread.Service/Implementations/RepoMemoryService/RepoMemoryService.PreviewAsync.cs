using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Memory;
using AIThread.Service.Memory;
using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    // Bangun satu rencana untuk pratinjau dan penulisan. Perubahan keputusan atau isi tujuan membatalkan versi lama.
    private async Task<Publication> PreviewAsync(RepoProject project, Checkpoint state, ILongMemoryDb db, CancellationToken ct)
    {
        var draft = state.Draft!;
        using var language = Lang.Use(draft.Language);
        var inspection = await InspectAsync(project, ct);
        var stale = inspection.Snapshot != new Snapshot(state.Commit!, state.Ref!)
            || PolicyHash(new WorkspaceScope(project.RootPath)) != draft.Policy;
        var branch = secrets.Redact(state.Ref!);
        var rows = await db.LongMemories.Where(m => m.ProjectKey == project.Key && m.Kind == MemoryKind.RepoBaseline
            && m.GitBranch == state.Ref).ToDictionaryAsync(m => m.Id, ct);
        await using var wiki = await business.CreateAsync(ct);
        var managed = await wiki.BusinessPages.AsNoTracking().Where(p => p.ProjectKey == project.Key
            && wiki.BusinessPageRevisions.Any(r => r.PageId == p.Id && r.EditKind == BusinessEditKind.RepoScan && r.ChangeNote == branch))
            .ToListAsync(ct);
        var pagesByModule = managed.GroupBy(p => p.Module, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var catalog = await modules.ListAsync(project.Key, includeMerged: true, ct);
        var changes = new List<ModuleChange>();
        var coverage = Lang.T($"Cuplikan dari {draft.Inspected} dari {draft.Eligible} file yang memenuhi syarat diperiksa. Tes tidak dijalankan; ini bukan bukti deployment.",
            $"Excerpts from {draft.Inspected} of {draft.Eligible} eligible files were inspected. Tests were not run; this is not deployment evidence.");
        var heading = Lang.T($"Baseline kode terkomit: `{branch}` · `{state.Commit}`. {coverage}",
            $"Committed-code baseline: `{branch}` · `{state.Commit}`. {coverage}");
        foreach (var group in state.Findings!.GroupBy(f => f.Module, StringComparer.OrdinalIgnoreCase))
        {
            var name = group.Key;
            if (ModuleRegistry.Resolve(catalog, name) is { } resolved && name != resolved) stale = true;
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"repo-baseline\n{project.Key}\n{state.Ref}\n{name.ToUpperInvariant()}"))[..16]);
            rows.TryGetValue(id, out var row);
            pagesByModule.TryGetValue(name, out var page);
            var removal = group.First().Removal;
            var approved = group.Where(f => f.State == "approve").ToArray();
            var proposed = "";
            if (approved.Length > 0)
            {
                var body = removal ? Lang.T("Modul ini tidak lagi terlihat dalam sumber yang dipindai.", "This module was not observed in the scanned sources.")
                    : string.Join('\n', approved.Select(f => $"- {f.Text} (`{f.File.Replace('`', '\'')}:{f.Line}`)"));
                var suffix = "\n\n" + body;
                proposed = draft.Deep && state.Deep?.ReusableModules.Contains(name, StringComparer.OrdinalIgnoreCase) == true &&
                    row != null && row.Description.EndsWith(suffix, StringComparison.Ordinal) ? row.Description : heading + suffix;
            }
            var preview = new RepoDraftModuleDto(name, row?.Description ?? "", proposed, page?.Content,
                page is not null && page.LastEditKind != BusinessEditKind.RepoScan, removal, group.Select(ToFinding).ToArray());
            changes.Add(new ModuleChange(id, preview, row, page));
        }
        var policy = policies?.Get(project.Id) ?? new LearningPolicy();
        var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            draft.Id, state.Target, policy, Entries = changes.Select(c => new { c.Preview, c.Page?.Version, PageId = c.Page?.Id })
        })));
        return new Publication(new RepoDraftDto(version, state.Commit!, stale, changes.Select(c => c.Preview).ToArray(),
            policy.Mode == "observe"), inspection, changes);
    }
}
