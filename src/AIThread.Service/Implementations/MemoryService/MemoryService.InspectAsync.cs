using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    public async Task<SmartMemoryReport> InspectAsync(Guid projectId, string? text, CancellationToken cancellationToken)
    {
        if (text?.Length > 500) throw new AppValidationException(Lang.T("Maksimal 500 karakter.", "Maximum 500 characters."));
        var projects = await LocalProjectsAsync(cancellationToken);
        var scope = projects.Find(projectId) ?? throw new AppValidationException(Lang.T("Project tidak ditemukan.", "Project not found."));
        var reviews = await _reviews.ReadAsync(scope.Key, scope.Id, cancellationToken);
        await using var db = await longStore.CreateAsync(cancellationToken);
        var query = WhereVisible(db.LongMemories.AsNoTracking(), scope, includeKnowledge: false).Where(m => m.Type == MemoryType.Project);
        var rows = await query.OrderByDescending(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync(cancellationToken);
        var sources = rows.Select(m => m.SourceThreadId).OfType<Guid>().Distinct().ToList();
        var evidence = new Dictionary<Guid, (int Files, bool Rollback, string? Tests)>();
        foreach (var batch in sources.Chunk(500))
        {
            await using var local = await dbFactory.CreateDbContextAsync(cancellationToken);
            var key = scope.Key;
            var threads = local.Threads.AsNoTracking().Where(t => batch.Contains(t.Id) && (t.ProjectId == projectId ||
                (key != null && t.Project != null && t.Project.ProjectKey == key))).Select(t => new
            {
                t.Id, t.RolledBackAt, t.UnitTestJson,
                Files = local.ThreadFileSnapshots.Count(f => f.ThreadRunId == t.Id && (f.Removed ? f.Existed : f.AfterHash != null && f.AfterHash != f.OriginalHash))
            });
            await foreach (var thread in threads.AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                var report = UnitTestReport.FromJson(thread.UnitTestJson);
                var verdict = report?.Outcome switch
                {
                    UnitTestReport.Failed => UnitTestReport.Failed,
                    UnitTestReport.Passed when report.Tests?.Any(t => t is { After: "failed" }) == true => UnitTestReport.Failed,
                    UnitTestReport.Passed when report.Tests?.Any(t => t is { After: "passed" }) == true => UnitTestReport.Passed,
                    _ => null
                };
                evidence[thread.Id] = (thread.Files, thread.RolledBackAt.HasValue, verdict);
            }
        }

        const int expiryDays = 180;
        var cutoff = DateTime.UtcNow.AddDays(-expiryDays);
        var items = new List<MemoryAssessment>(rows.Count);
        foreach (var row in rows)
        {
            var fingerprint = SmartMemoryReviews.Fingerprint(row);
            var review = reviews.Current(row, fingerprint);
            var source = evidence.GetValueOrDefault(row.SourceThreadId.GetValueOrDefault());
            var reference = review is { Retired: false } ? review.At : row.UpdatedAt ?? row.CreatedAt;
            var expired = reference <= cutoff;
            var score = source.Rollback || review?.Retired == true ? 0 : Math.Clamp(20 + (source.Files > 0 ? 20 : 0)
                + (source.Tests == "passed" ? 30 : source.Tests == "failed" ? -20 : 0) + (review != null ? 30 : 0) - (expired ? 15 : 0), 0, 100);
            var facts = new MemoryEvidence(source.Files, source.Tests, source.Rollback, review is { Retired: false } ? review.At : null,
                review is { Retired: true } ? review.At : null, reference, expired, score);
            items.Add(new MemoryAssessment(ToDto(row, projects), SmartMemoryReviews.Version(fingerprint, review), facts));
        }
        var selected = await SearchAsync(new MemorySearch(projectId, Text: text, Take: 20), cancellationToken);
        return new SmartMemoryReport(items, SmartMemoryCandidates.Find(items, cancellationToken), selected, rows.Count, expiryDays);
    }
}
