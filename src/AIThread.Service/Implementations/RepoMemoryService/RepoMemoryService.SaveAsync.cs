using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Common.Memory;
using AIThread.Data.Memory;
using AIThread.Service.Business;
using AIThread.Service.Memory;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private async Task SaveAsync(RepoProject project, string gitRef, Publication plan, ILongMemoryDb db, CancellationToken ct)
    {
        if (plan.Changes.Any(c => c.Preview.Proposed.Length > BusinessPageStore.MaxContentChars))
            throw new AppValidationException(Lang.T("Isi modul terlalu panjang. Kurangi jumlah temuan yang disetujui.",
                "Module content is too long. Approve fewer findings."));
        var branch = secrets.Redact(gitRef);
        var title = Lang.T($"Baseline repo ({branch})", $"Repository baseline ({branch})");
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var (id, item, existing, page) in plan.Changes)
        {
            var content = item.Proposed;
            if (content.Length == 0) continue;
            var approved = item.Findings.Where(f => f.State == "approve").ToArray();
            var summary = item.Removal ? content[(content.LastIndexOf('\n') + 1)..] : approved[0].Text;
            var labels = page?.Labels ?? "";
            if (item.Removal)
            {
                if (existing != null) db.LongMemories.Remove(existing);
                if (page == null) continue;
            }
            else if (existing?.Description != content)
            {
                var (name, _) = await modules.EnsureAsync(project.Key, item.Module, cancellationToken: ct);
                if (name != item.Module) throw DraftChanged;
                var paths = approved.Select(f => f.File).Distinct().ToArray();
                var layers = paths.Select(CodeMapHeuristics.Layer).OfType<MemoryLayer>().Distinct().Order().ToArray();
                var keywords = MemoryLabels.Keywords(paths.Select(Path.GetFileNameWithoutExtension).Append(name));
                labels = string.Join(", ", keywords);
                var row = existing ?? new LongMemory { Id = id, Type = MemoryType.Project, Kind = MemoryKind.RepoBaseline,
                    ProjectKey = project.Key, CreatedAt = now };
                if (existing == null) db.LongMemories.Add(row);
                row.ProjectId = project.Id;
                row.ProjectName = project.Name;
                row.Module = name;
                row.GitBranch = gitRef;
                row.GitCommit = plan.Dto.Commit;
                row.PromotedAt = now;
                row.UpdatedAt = now;
                row.LabelVersion = MemoryLabels.CurrentVersion;
                row.Layers = MemoryLabels.LayersCsv(layers);
                row.Keywords = MemoryLabels.JoinCsv(keywords);
                row.Label = MemoryLabels.Compose(MemoryLabels.Display(null, name, layers, MemoryKind.RepoBaseline), keywords);
                row.Description = content;
            }
            if (item.ManualWiki || page?.Content == content) continue;
            await pages.SaveAsync(new BusinessPageDraft(page?.Id, project.Key, project.Name, item.Module, page?.Title ?? title,
                summary, labels, content, false, page?.Version, BusinessEditKind.RepoScan, "AIT", branch, []), ct);
        }
        await db.SaveChangesAsync(ct);
    }
}
