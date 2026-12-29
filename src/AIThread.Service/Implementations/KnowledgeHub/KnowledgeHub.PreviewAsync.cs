using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Desktop;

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
            if (options.Claude) settings.Add(Lang.T("Konfigurasi MCP Claude Desktop", "Claude Desktop MCP configuration"));
            if (options.Codex) settings.Add(CodexMcpConfig.FileName);
            if (options.Antigravity) settings.Add(DesktopIntegration.AntigravityConfigFile);
            foreach (var client in HubClients.All)
                if (HasKnowledge(options, client.Id) && DesktopIntegration.CliPart(client.Id) is not null)
                    settings.Add(DesktopIntegration.CliConfigFile(client.Id));
            var backup = Directory.Exists(Path.Combine(_directory, session.Project.Id.ToString("N")));
            return Task.FromResult(new HubPreviewDto(files.ToArray(), settings.ToArray(), backup, Directory.Exists(root), []));
        }, ct);
}
