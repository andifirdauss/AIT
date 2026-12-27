using AIThread.Common.DTOs;
using AIThread.Service.Desktop;
using AIThread.Service.Models;
using AIThread.Service.Workspace.Desktop;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubProjectDto> DisableAsync(Guid projectId, CancellationToken ct, bool confirmed = true) =>
        WithProjectAsync(projectId, false, session =>
        {
            if (!confirmed) throw new AppValidationException(AIThread.Common.Localization.Lang.T(
                "Konfirmasi diperlukan untuk menonaktifkan dan melepas koneksi Knowledge Hub.",
                "Confirmation is required to disable and release the Knowledge Hub connection."));
            var (project, state, _) = session;
            if (!File.Exists(session.Path)) return Task.FromResult(View(session));
            state.Enabled = false;
            _prepared.TryRemove(projectId, out _);
            state.LastPreparedAt = null;
            state.CursorLinked = state.ClaudeLinked = state.CodexLinked = false;
            Save(session); // Revoke access even when a client config is read-only or the checkout has disappeared.
            HubHeadCheckpoint.For(projectId).Clear();
            var result = DesktopIntegration.Configure(projectId, project.RootPath, state.Port, false, false, false, desktopPaths);
            state.Warnings = result.Warnings;
            state.BridgeWarning = HubFiles.Clean(project.RootPath, state.Exports);
            if (state.Key != project.ProjectKey) state.Key = "";
            Save(session);
            return Task.FromResult(View(session));
        }, ct);
}
