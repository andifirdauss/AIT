using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Desktop;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubPreviewDto> PreviewAsync(Guid projectId, HubEnableRequest options, CancellationToken ct) =>
        WithProjectAsync(projectId, false, session =>
        {
            var root = session.Project.RootPath;
            var files = new List<string>();
            var settings = new List<string>();
            if (options.Files) files.AddRange([HubFiles.Context, HubFiles.Schema, HubFiles.Inbox + "/"]);
            if (options.Cursor) settings.AddRange([".cursor/mcp.json", ".cursor/hooks.json", ".cursor/rules/ait-knowledge.mdc"]);
            if (options.Claude) settings.Add("Claude Desktop MCP configuration");
            if (options.Codex) settings.Add(CodexMcpConfig.FileName);
            var backup = Directory.Exists(Path.Combine(_directory, session.Project.Id.ToString("N")));
            return Task.FromResult(new HubPreviewDto(files.ToArray(), settings.ToArray(), backup, Directory.Exists(root), []));
        }, ct);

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
