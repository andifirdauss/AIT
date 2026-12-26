using AIThread.Common.Entities;
using AIThread.Common.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Business;

public sealed partial class BusinessMemoryWriter
{
    // Tujuan: merutekan digest thread ke halaman wiki bisnis lalu membuat atau memperbarui halaman tersebut.
    // Edge case: halaman yang gagal ditulis dicatat sebagai peringatan dan thread-nya tetap menunggu batch berikutnya.
    public async Task<BusinessBatchResult> WriteAsync(string projectKey, string projectName, IReadOnlyList<ThreadDigest> threads, CancellationToken cancellationToken)
    {
        var model = await ResolveModelAsync(cancellationToken);
        var author = (await settingService.GetRuntimeAsync(cancellationToken)).EffectiveDeveloperName;
        var warnings = new List<string>();
        var labels = threads.Select((t, i) => (Label: $"T{i + 1}", Thread: t)).ToDictionary(x => x.Label, x => x.Thread);

        List<BusinessPage> existing;
        await using (var db = await store.CreateAsync(cancellationToken))
            existing = await db.BusinessPages.AsNoTracking().Where(p => p.ProjectKey == projectKey
                && !db.BusinessPageRevisions.Any(r => r.PageId == p.Id && r.EditKind == AIThread.Common.Enums.BusinessEditKind.RepoScan))
                .ToListAsync(cancellationToken);

        var plan = await RouteAsync(model, projectName, existing, labels, cancellationToken);
        if (plan is null)
        {
            warnings.Add(Lang.T("Pilihan halaman wiki tidak valid. Seluruh batch tetap mengantre untuk dicoba lagi.",
                "Invalid wiki page selection. The entire batch remains queued for the next run."));
            return new BusinessBatchResult([], 0, 0, 0, warnings);
        }

        int created = 0, updated = 0, images = 0;
        var failedThreads = new HashSet<Guid>();
        foreach (var target in plan)
        {
            if (target.Page is { AutoUpdate: false }) continue;

            try
            {
                var saved = await WritePageAsync(model, author, projectKey, projectName, target, cancellationToken);
                if (saved.Created) created++;
                else updated++;
                images += saved.Images;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Business page {Module} — {Title} could not be written.", target.Module, target.Title);
                warnings.Add(Lang.T($"Halaman '{target.Module} — {target.Title}' gagal ditulis: {ex.Message}", $"Page '{target.Module} — {target.Title}' could not be written: {ex.Message}"));
                foreach (var thread in target.Threads) failedThreads.Add(thread.ThreadId);
            }
        }

        var digested = threads.Select(t => t.ThreadId).Where(id => !failedThreads.Contains(id)).ToList();
        return new BusinessBatchResult(digested, created, updated, images, warnings);
    }
}
