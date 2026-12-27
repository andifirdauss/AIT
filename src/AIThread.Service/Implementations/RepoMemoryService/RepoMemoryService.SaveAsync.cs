using System.Security.Cryptography;
using System.Text;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Common.Memory;
using AIThread.Service.Business;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private async Task SaveAsync(RepoProject project, Snapshot snapshot, IReadOnlyList<Observation> observations,
        int inspected, int eligible, CancellationToken cancellationToken, string[]? reusableModules = null)
    {
        var canonical = new List<Observation>(observations.Count);
        var reusable = reusableModules?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in observations.GroupBy(o => o.Module, StringComparer.OrdinalIgnoreCase))
        {
            var (name, _) = await modules.EnsureAsync(project.Key, group.Key, cancellationToken: cancellationToken);
            canonical.AddRange(group.Select(o => o with { Module = name }));
        }

        var branch = secrets.Redact(snapshot.Ref);
        var coverage = Lang.T($"Cuplikan dari {inspected} dari {eligible} file yang memenuhi syarat diperiksa. Tes tidak dijalankan; ini bukan bukti deployment.",
            $"Excerpts from {inspected} of {eligible} eligible files were inspected. Tests were not run; this is not deployment evidence.");
        var sourceNote = Lang.T($"Baseline kode terkomit: `{branch}` · `{snapshot.Commit}`. {coverage}",
            $"Committed-code baseline: `{branch}` · `{snapshot.Commit}`. {coverage}");
        var title = Lang.T($"Baseline repo ({branch})", $"Repository baseline ({branch})");
        var now = clock.GetUtcNow().UtcDateTime;

        await using var longDb = await memory.CreateAsync(cancellationToken);
        var oldRows = await longDb.LongMemories.Where(m => m.ProjectKey == project.Key && m.Kind == MemoryKind.RepoBaseline
            && m.GitBranch == snapshot.Ref).ToListAsync(cancellationToken);
        await using var wikiDb = await business.CreateAsync(cancellationToken);
        var managedPages = await wikiDb.BusinessPages.AsNoTracking().Where(p => p.ProjectKey == project.Key
            && wikiDb.BusinessPageRevisions.Any(r => r.PageId == p.Id && r.EditKind == BusinessEditKind.RepoScan && r.ChangeNote == branch))
            .ToListAsync(cancellationToken);
        var existing = oldRows.ToDictionary(r => r.Id);
        var byModule = managedPages.GroupBy(p => p.Module, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var written = new HashSet<Guid>();
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in canonical.GroupBy(o => o.Module, StringComparer.OrdinalIgnoreCase))
        {
            covered.Add(group.Key);
            var summary = group.First().Summary;
            var content = $"{sourceNote}\n\n{summary}\n\n{string.Join('\n', group.SelectMany(o => o.Content.Split('\n')).Distinct())}";
            if (content.Length > BusinessPageStore.MaxContentChars) content = content[..BusinessPageStore.MaxContentChars];
            var paths = group.SelectMany(o => o.Sources).Distinct().ToArray();
            var layers = paths.Select(p => p.Layer).OfType<MemoryLayer>().Distinct().Order().ToArray();
            var keywords = MemoryLabels.Keywords(paths.Select(p => Path.GetFileNameWithoutExtension(p.Path)).Append(group.Key));
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"repo-baseline\n{project.Key}\n{snapshot.Ref}\n{group.Key.ToUpperInvariant()}"))[..16]);
            existing.TryGetValue(id, out var row);
            byModule.TryGetValue(group.Key, out var page);
            // Preserve the last evidenced commit and wiki version of an unchanged module. If a quick scan,
            // another clone or a storage switch changed the body, rebuild it from the full cached evidence.
            if (reusable?.Contains(group.Key) == true && row is not null && page is not null)
            {
                var body = content.AsSpan(sourceNote.Length);
                if (row.Description.AsSpan().EndsWith(body, StringComparison.Ordinal) &&
                    (page.LastEditKind != BusinessEditKind.RepoScan || page.Content.AsSpan().EndsWith(body, StringComparison.Ordinal)))
                {
                    written.Add(id);
                    continue;
                }
            }
            if (row is null)
            {
                row = new LongMemory { Id = id, Type = MemoryType.Project, Kind = MemoryKind.RepoBaseline, ProjectKey = project.Key, CreatedAt = now };
                longDb.LongMemories.Add(row);
            }
            written.Add(id);
            row.ProjectId = project.Id;
            row.ProjectName = project.Name;
            row.Module = group.Key;
            row.GitBranch = snapshot.Ref;
            row.GitCommit = snapshot.Commit;
            row.PromotedAt = now;
            row.UpdatedAt = now;
            row.LabelVersion = MemoryLabels.CurrentVersion;
            row.Layers = MemoryLabels.LayersCsv(layers);
            row.Keywords = MemoryLabels.JoinCsv(keywords);
            row.Label = MemoryLabels.Compose(MemoryLabels.Display(null, group.Key, layers, MemoryKind.RepoBaseline), keywords);
            row.Description = content;

            if (page is not null && page.LastEditKind != BusinessEditKind.RepoScan) continue;
            if (page?.Content == content) continue;
            await pages.SaveAsync(new BusinessPageDraft(page?.Id, project.Key, project.Name, group.Key, page?.Title ?? title, summary,
                string.Join(", ", keywords), content, false, page?.Version, BusinessEditKind.RepoScan, "AIT", branch, []), cancellationToken);
        }

        foreach (var page in managedPages.Where(p => p.LastEditKind == BusinessEditKind.RepoScan && !covered.Contains(p.Module)))
        {
            var summary = Lang.T("Modul tidak terlihat dalam cuplikan pemindaian ini.", "This module was not observed in the excerpts from this scan.");
            var content = $"{sourceNote}\n\n{summary}";
            if (page.Content == content || (reusable is not null && page.Summary == summary && page.Content.EndsWith(summary, StringComparison.Ordinal))) continue;
            await pages.SaveAsync(new BusinessPageDraft(page.Id, project.Key, project.Name, page.Module, page.Title, summary, page.Labels,
                content, false, page.Version, BusinessEditKind.RepoScan, "AIT", branch, []), cancellationToken);
        }

        longDb.LongMemories.RemoveRange(oldRows.Where(row => !written.Contains(row.Id)));
        await longDb.SaveChangesAsync(cancellationToken);
    }
}
