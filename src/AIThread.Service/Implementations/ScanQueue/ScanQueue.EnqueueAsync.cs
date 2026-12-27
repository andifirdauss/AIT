using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ScanQueue
{
    public async Task<ScanJobDto> EnqueueAsync(Guid projectId, string mode, CancellationToken cancellationToken) =>
        (await EnqueueAsync([projectId], mode, cancellationToken))[0];

    public async Task<IReadOnlyList<ScanJobDto>> EnqueueAsync(Guid[] projectIds, string mode, CancellationToken cancellationToken)
    {
        if (mode is not ("quick" or "deep"))
            throw new AppValidationException(Lang.T("Pilih pemindaian cepat atau mendalam.", "Choose a quick or deep scan."));
        var ids = projectIds.Distinct().ToArray();
        await using var db = await projects.CreateDbContextAsync(cancellationToken);
        var targets = await db.Projects.Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.RootPath, p.ProjectKey })
            .ToDictionaryAsync(p => p.Id, p => new Target(p.RootPath, p.ProjectKey), cancellationToken);
        if (ids.Length == 0 || targets.Count != ids.Length)
            throw new AppValidationException(Lang.T("Proyek tidak ditemukan.", "Project not found."));

        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_shutdown) throw new AppValidationException(Lang.T("AIT sedang berhenti.", "AIT is shutting down."));
            var existing = _jobs.ToDictionary(j => j.Status.ProjectId);
            var accepted = new List<ScanJobDto>(ids.Length);
            var additions = new List<Job>();
            foreach (var id in ids)
            {
                if (existing.TryGetValue(id, out var job) && job.Status.State is "queued" or "running" or "stopping")
                {
                    if (job.Status.State == "stopping" || job.Status.Mode != mode || job.Target != targets[id])
                        throw new AppValidationException(Lang.T("Tunggu pemindaian proyek ini selesai atau berhenti.",
                            "Wait for this project’s scan to finish or stop."));
                    accepted.Add(job.Status);
                    continue;
                }
                var status = new ScanJobDto(Guid.NewGuid(), id, mode, "queued", clock.GetUtcNow().UtcDateTime);
                additions.Add(new Job(status, targets[id], Lang.Current));
                accepted.Add(status);
            }
            if (additions.Count == 0) return accepted;
            var replaced = additions.Select(j => j.Status.ProjectId).ToHashSet();
            var next = _jobs.Where(j => !replaced.Contains(j.Status.ProjectId)).Concat(additions).ToList();
            if (!Save(next))
                throw new AppValidationException(Lang.T("Antrean pemindaian tidak bisa disimpan. Periksa izin tulis dan ruang disk.",
                    "Cannot save the scan queue. Check write permissions and free disk space."));
            _jobs = next;
            _ready.Writer.TryWrite(true);
            return accepted;
        }
    }
}
