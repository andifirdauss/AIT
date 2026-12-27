using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Desktop;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubConnectionTestDto> TestAsync(Guid projectId, HubEnableRequest options, CancellationToken ct) =>
        WithProjectAsync(projectId, false, session =>
        {
            var warnings = new List<string>();
            try { DesktopStore.CheckPath(session.Project.RootPath); }
            catch (AppValidationException ex) { warnings.Add(ex.Message); }
            if (!Directory.Exists(session.Project.RootPath)) warnings.Add(Lang.T("Folder project tidak ditemukan.", "Project folder was not found."));
            if (options.Files && !Directory.Exists(Path.Combine(session.Project.RootPath, ".git")))
                warnings.Add(Lang.T("Folder project belum terdeteksi sebagai checkout Git.", "The project folder is not detected as a Git checkout."));
            return Task.FromResult(new HubConnectionTestDto(warnings.Count == 0, warnings.ToArray()));
        }, ct);
}
