using AIThread.Common.Enums;
using AIThread.Common.Localization;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // Read the saved verdict at both request and approval time. Completed means edits landed, not that they passed.
    private async Task<string?> PublishBlockerAsync(Guid projectId, IReadOnlyList<Guid> sourceThreadIds, CancellationToken cancellationToken)
    {
        if (sourceThreadIds.Count == 0) return Lang.T("tidak ada perubahan dari thread yang bisa diterbitkan.", "no thread changes are available to publish.");

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var sources = await db.Threads.AsNoTracking()
            .Where(t => t.ProjectId == projectId && sourceThreadIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Status, t.RolledBackAt, t.VerificationJson, t.VerificationMs, t.UnitTestJson, t.TestingJson,
                IncompleteTaskKeys = t.Tasks.Where(task => task.Order > 0 && task.Status != ThreadTaskStatus.Succeeded).Select(task => task.TaskKey).ToList() })
            .ToDictionaryAsync(t => t.Id, cancellationToken);

        foreach (var id in sourceThreadIds)
        {
            var label = ThreadAnchor.ShortId(id);
            if (!sources.TryGetValue(id, out var source) || source.Status != ThreadStatus.Completed || source.RolledBackAt is not null)
                return Lang.T($"thread sumber {label} belum selesai atau perubahannya sudah dibatalkan.", $"source thread {label} is not completed or was rolled back.");
            if (source.IncompleteTaskKeys.Any(key => !FinalReport.IsFixTask(key)))
                return Lang.T($"tidak semua tugas thread {label} berhasil.", $"not all tasks in thread {label} succeeded.");

            var verification = VerificationReport.FromJson(source.VerificationJson);
            if (verification?.Outcome == VerificationReport.Failed || verification is null && source.VerificationMs is not null)
                return Lang.T($"verifikasi thread {label} gagal atau terhenti.", $"verification for thread {label} failed or was interrupted.");
            if (UnitTestReport.FromJson(source.UnitTestJson)?.Outcome == UnitTestReport.Failed)
                return Lang.T($"unit test thread {label} gagal.", $"unit tests for thread {label} failed.");
            if (TestingReport.FromJson(source.TestingJson)?.Outcome == TestingReport.Failed)
                return Lang.T($"testing thread {label} gagal.", $"testing for thread {label} failed.");
            // Recheck evidence, not just the label: older versions could mark an empty check or locked build as passed.
            if (verification is not { Outcome: VerificationReport.Passed, Rounds.Count: > 0 } ||
                (verification.Rounds.LastOrDefault(r => r.Build is not null)?.Build is { Status: not "passed" }) ||
                (verification.Rounds[^1].Review is { Error: not null }) ||
                verification.Rounds[^1] is not ({ Build.Status: "passed" } or { Review: { Approved: true, Error: null } } or { UnitTests.Passed: > 0 }))
                return Lang.T($"thread {label} belum punya verifikasi yang lulus.", $"thread {label} does not have a passing verification.");
        }
        return null;
    }
}
