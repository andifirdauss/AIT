using System.Text;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Business;

public sealed partial class BusinessDigestCollector
{
    // Tujuan: mengambil batch thread yang belum dirangkum menjadi digest untuk pemrosesan wiki.
    // Proses: membatasi jumlah karakter dan gambar; jika ruang tersisa, menambahkan digest commit di luar AIT.
    public async Task<IReadOnlyList<ThreadDigest>> NextBatchAsync(string projectKey, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var threads = await Pending(db, projectKey)
            .OrderBy(t => t.CompletedAt ?? t.CreatedAt)
            .Take(MaxThreadsPerBatch)
            .Select(t => new
            {
                t.Id, t.Prompt, t.PlanSummary, t.PlanJson, t.FinalResponse, t.CompletedAt,
                t.RolledBackAt, t.VerificationJson, t.VerificationMs, t.UnitTestJson, t.UnitTestMs, t.TestingJson, t.TestingMs,
                Tasks = t.Tasks.Where(k => k.Order > 0).OrderBy(k => k.Order)
                    .Select(k => new { k.TaskKey, k.Title, k.FilePath, k.Action, k.Status, k.Summary }).ToList()
            })
            .ToListAsync(cancellationToken);
        if (threads.Count == 0) return await CommitDigestsAsync(projectKey, MaxThreadsPerBatch, 0, cancellationToken);

        var ids = threads.Select(t => t.Id).ToList();
        var attachments = await db.ThreadAttachments.AsNoTracking()
            .Where(a => ids.Contains(a.ThreadRunId))
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(cancellationToken);

        var digests = new List<ThreadDigest>();
        var chars = 0;
        var images = 0;
        foreach (var thread in threads)
        {
            var text = new StringBuilder();
            // Count all planned tasks, even when the text below is clipped to fit the batch.
            var evidence = ChangeEvidence.From(thread.Tasks.Select(t => (t.TaskKey, t.Status)), thread.RolledBackAt is not null,
                thread.VerificationJson, thread.VerificationMs, thread.UnitTestJson, thread.UnitTestMs, thread.TestingJson, thread.TestingMs);
            text.Append("AIT evidence: ").Append(evidence.ForModel()).Append('\n');
            text.Append("Request: ").Append(Clip(thread.Prompt, MaxPromptChars)).Append('\n');
            if (!string.IsNullOrWhiteSpace(thread.PlanSummary)) text.Append("Plan: ").Append(thread.PlanSummary).Append('\n');
            if (thread.PlanJson is { } json && ThreadPlan.TryParse(json, out var plan, out _) && plan!.Contract.Count > 0)
            {
                text.Append("Agreed names:\n");
                foreach (var item in plan.Contract.Take(40))
                    text.Append($"- {item.Name}: {item.Value}{(string.IsNullOrWhiteSpace(item.Note) ? string.Empty : $" ({item.Note})")}\n");
            }
            if (thread.Tasks.Count > 0)
            {
                text.Append("Changes:\n");
                foreach (var task in thread.Tasks.Take(MaxTasks))
                    text.Append($"- [{task.Status}] {task.Action} {task.FilePath}: {task.Summary ?? task.Title}\n");
            }
            if (UnitTestReport.FromJson(thread.UnitTestJson) is { Tests.Count: > 0 } tests)
            {
                text.Append("Catalog references (link a rule only when the test explicitly verifies its behavior; never infer from a shared module):\n");
                foreach (var test in tests.Tests.Where(t => t is { Id: not null, After: "passed" } && t.Verdict is UnitTestReportItem.Ok or UnitTestReportItem.Fixed).Take(12))
                    text.Append($"- {test.Number}: {Clip(test.Title ?? string.Empty, 140)}\n");
            }
            if (!string.IsNullOrWhiteSpace(thread.FinalResponse)) text.Append("Final reply: ").Append(Clip(thread.FinalResponse, MaxReplyChars)).Append('\n');

            // A batch always holds at least one thread, however long.
            if (digests.Count > 0 && chars + text.Length > MaxCharsPerBatch) break;
            chars += text.Length;

            var threadImages = attachments
                .Where(a => a.ThreadRunId == thread.Id)
                .Take(Math.Max(0, MaxImagesPerBatch - images))
                .Select(a => new ImageAttachment(a.MediaType, Convert.ToBase64String(a.Data)))
                .ToList();
            images += threadImages.Count;
            digests.Add(new ThreadDigest(thread.Id, text.ToString(), threadImages) { Evidence = evidence });
        }
        // Commits made outside AIT fill what is left of the batch.
        digests.AddRange(await CommitDigestsAsync(projectKey, MaxThreadsPerBatch - digests.Count, chars, cancellationToken));
        return digests;
    }
}
