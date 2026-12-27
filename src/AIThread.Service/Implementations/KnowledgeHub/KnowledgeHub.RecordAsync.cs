using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Common.Memory;
using AIThread.Service.Models;
using AIThread.Service.Security;
using AIThread.Service.Workspace.Desktop;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private async Task<HubReportDto> RecordAsync(Session session, HubReportRequest request, string source, CancellationToken ct)
    {
        var (project, state, _) = session;
        if (string.IsNullOrWhiteSpace(request.Module) || request.Module.Length > 100 || string.IsNullOrWhiteSpace(request.Summary)
            || request.Summary.Length > 3000 || request.Tests?.Length > 500 || request.Files?.Length > MaxFiles
            || request.Keywords?.Length > 16 || request.Keywords?.Any(k => string.IsNullOrWhiteSpace(k) || k.Length > 100) == true
            || request.Commit is { } sha && (sha.Length is not (40 or 64) || !sha.All(char.IsAsciiHexDigit)))
            throw new AppValidationException(Lang.T("Isi modul dan ringkasan, lalu periksa batas laporan serta SHA commit lengkap.",
                "Provide a module and summary, and check report limits and the full commit SHA."));
        var keys = SecretPolicy.Load(project.RootPath).Keys;
        var module = MemoryLabels.Module(Mask(request.Module, keys)) ?? throw new AppValidationException(Lang.T("Modul tidak valid.", "Invalid module."));
        var summary = Mask(request.Summary.Trim(), keys);
        var tests = string.IsNullOrWhiteSpace(request.Tests) ? null : Mask(request.Tests.Trim(), keys);
        var paths = request.Files ?? [];
        if (paths.Any(f => string.IsNullOrWhiteSpace(f) || f.Length > 400 || f.Any(char.IsControl) || !HubWatchPaths.IsSource(project.RootPath, f) || f != Mask(f)))
            throw new AppValidationException(Lang.T("Gunakan hanya path relatif file proyek yang tidak dilindungi.", "Use only unprotected project-relative file paths."));
        paths = paths.Select(f => f.Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var keywords = MemoryLabels.Keywords((request.Keywords ?? []).Select(k => Mask(k, keys)).Append("DesktopAI").Append("KnowledgeHub"), module).ToArray();
        var change = request.ChangeId is { } changeId ? state.Changes.Find(c => c.Id == changeId)
            : paths.Length == 0 ? null : state.Changes.FindLast(c => (request.Commit is null || c.Commit == request.Commit)
                && c.Files.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(paths));
        var commit = request.Commit?.ToLowerInvariant() ?? change?.Commit;
        var duplicate = state.Reports.LastOrDefault(r => r.Module == module && r.Summary == summary && r.Tests == tests
            && r.Business == request.Business && r.Files.SequenceEqual(paths) && r.Commit == commit && r.Keywords.SequenceEqual(keywords)
            && (change is null ? request.ChangeId is null || r.ChangeId == request.ChangeId : r.ChangeId == change.Id));
        if (duplicate is not null) return duplicate;
        if (request.ChangeId is not null && (change is null || (change.Commit is not null && change.Commit != commit)
            || !change.Files.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(paths)))
            throw new AppValidationException(Lang.T("Perubahan tidak ditemukan atau daftar file tidak cocok.", "Change not found or file list does not match."));
        if (state.Reports.Count >= MaxQueue)
        {
            var reviewed = state.Reports.FindIndex(r => r.Status != "Pending");
            if (reviewed < 0) throw new AppValidationException(Lang.T("Tinjau laporan yang menunggu terlebih dahulu.", "Review pending reports first."));
            state.Reports.RemoveAt(reviewed);
        }
        var verified = paths.Length > 0 && await MatchesGitAsync(project.RootPath, paths, commit, ct);
        var tested = await VerifiedTestsAsync(session, tests, paths, ct);
        var report = new HubReportDto(Guid.NewGuid(), module, summary, paths, keywords, tests, request.Business, commit, change?.Id,
            source, clock.GetUtcNow().UtcDateTime, "Pending", verified, verified && commit is not null, tested);
        state.Reports.Add(report);
        _prepared.TryRemove(project.Id, out _);
        Activity(session, HubActivityKind.Report, source, Lang.T($"Laporan {module} menunggu tinjauan.", $"{module} report awaiting review."));
        Notify(session, "report", Lang.T($"Laporan {module} menunggu tinjauan di Knowledge Hub.",
            $"{module} report awaiting review in Knowledge Hub."));
        return report;
    }
}
