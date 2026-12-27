using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubProjectDto> ReviewAsync(Guid projectId, Guid reportId, bool approve, CancellationToken ct) =>
        WithProjectAsync(projectId, true, async session =>
        {
            var state = session.State;
            var index = state.Reports.FindIndex(r => r.Id == reportId);
            if (index < 0) throw new AppValidationException(Lang.T("Laporan tidak ditemukan.", "Report not found."));
            var report = state.Reports[index];
            if (report.Status != "Pending") return View(session);
            if (approve)
            {
                var verified = report.Files.Length > 0 && await MatchesGitAsync(session.Project.RootPath, report.Files, report.Commit, ct);
                var tested = await VerifiedTestsAsync(session, report.Tests, report.Files, ct);
                if (report.CodeVerified && !verified || report.TestVerified && !tested)
                {
                    state.Reports[index] = report with { CodeVerified = verified, Committed = verified && report.Commit is not null, TestVerified = tested };
                    Save(session);
                    throw new AppValidationException(Lang.T("Bukti file berubah. Muat ulang dan tinjau kembali.", "File evidence changed. Refresh and review again."));
                }
                report = report with { CodeVerified = verified, Committed = verified && report.Commit is not null, TestVerified = tested };
                var marker = $"AIT Desktop · {report.Id:N}";
                var note = $"{report.Summary}\n\n{marker} · {report.Source}";
                if (verified) note += "\n" + string.Join(", ", report.Files);
                if (report.Committed) note += "\nGit: " + report.Commit;
                if (tested) note += Lang.T("\nTes lulus: ", "\nTests passed: ") + report.Tests;
                // Immutable marker makes retry after a crash between the remote write and local acknowledgement safe.
                if (report.Business)
                {
                    var title = $"{report.Module} · {marker}";
                    if (!(await wiki.GetPagesAsync(projectId, ct)).Any(p => p.Title == title))
                        await wiki.CreatePageAsync(new SaveBusinessPageRequest(projectId, report.Module, title,
                            Clip(report.Summary, 990), Clip(string.Join(", ", report.Keywords), 490), note, AutoUpdate: false), ct);
                }
                else
                {
                    var existing = await memory.QueryAsync(new MemoryQuery(null, MemoryType.Project, projectId, marker, PageSize: 1), ct);
                    if (existing.Items.Count == 0)
                        await memory.AddShortAsync(new SaveMemoryRequest(MemoryType.Project, projectId, report.Module,
                            MemoryKind.Change, report.Keywords, $"### {report.Module} · {report.Source}\n{note}"), cancellationToken: ct);
                }
                if (report.ChangeId is { } changeId) state.Changes.RemoveAll(c => c.Id == changeId);
            }
            state.Reports[index] = report with { Status = approve ? "Approved" : "Rejected" };
            state.LastActivityAt = clock.GetUtcNow().UtcDateTime;
            state.LastActivity = approve
                ? Lang.T($"Laporan {report.Module} disetujui dan disimpan.", $"{report.Module} report approved and saved.")
                : Lang.T($"Laporan {report.Module} ditolak.", $"{report.Module} report rejected.");
            _prepared.TryRemove(projectId, out _);
            Activity(session, HubActivityKind.Report, "web", state.LastActivity);
            Save(session);
            if (state.Options.AutoRefresh) await PrepareAsync(session, ct);
            return View(session);
        }, ct);
}
