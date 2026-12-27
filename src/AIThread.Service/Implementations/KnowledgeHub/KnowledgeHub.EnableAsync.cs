using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Desktop;
using AIThread.Service.Models;
using AIThread.Service.Security;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubProjectDto> EnableAsync(Guid projectId, HubEnableRequest options, int port, CancellationToken ct) =>
        WithProjectAsync(projectId, false, async session =>
        {
            var (p, state, _) = session;
            if (options.DesktopBudgetTokens is < 256 or > 12000 || options.FileBudgetChars is < 1024 or > 120000)
                throw new AppValidationException(Lang.T("Batas konteks: 256–12000 token desktop dan 1024–120000 karakter file.",
                    "Context limits: 256–12000 desktop tokens and 1024–120000 file characters."));
            DesktopStore.CheckPath(p.RootPath);
            if (!Directory.Exists(p.RootPath) || string.IsNullOrWhiteSpace(p.ProjectKey) || SecretPaths.IsProtected(p.RootPath, null, null)
                || Path.GetPathRoot(p.RootPath) == p.RootPath || Path.TrimEndingDirectorySeparator(p.RootPath).Equals(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase))
                throw new AppValidationException(Lang.T("Pilih folder proyek lokal yang tersedia, bukan root drive atau tautan.",
                    "Select an available local project folder, not a drive root or link."));
            if (state.Key.Length > 0 && (state.Key != p.ProjectKey || state.Root != p.RootPath))
                throw new AppValidationException(Lang.T("Identitas proyek berubah. Nonaktifkan hub terlebih dulu.", "Project identity changed. Disable the hub first."));
            var cleanup = !options.Files && state.Exports.Count > 0 ? HubFiles.Clean(p.RootPath, state.Exports) : null;
            var warning = await HubFiles.IgnoreAsync(p.RootPath, options.Cursor, options.Files, ct);
            var codexWarning = options.Codex ? await HubFiles.IgnoreAsync(p.RootPath, [CodexMcpConfig.FileName], ct) : null;
            var linked = DesktopIntegration.Configure(projectId, p.RootPath, port, options.Cursor, options.Claude, options.Files,
                desktopPaths, codexWarning is null ? options.Codex : null);
            state.Enabled = true;
            state.Options = options;
            _prepared.TryRemove(projectId, out _);
            state.LastPreparedAt = null;
            state.Port = port;
            state.Root = p.RootPath;
            state.Key = p.ProjectKey;
            state.CursorLinked = options.Cursor && linked.Cursor;
            state.ClaudeLinked = options.Claude && linked.Claude;
            state.CodexLinked = linked.Codex;
            state.Warnings = warning is null ? linked.Warnings : [.. linked.Warnings, warning];
            if (codexWarning is not null) state.Warnings = [.. state.Warnings, $"{CodexMcpConfig.FileName}: {codexWarning}"];
            state.BridgeWarning = cleanup;
            Save(session);
            if (options.Files) await ExchangeAsync(session, ct);
            return View(session, justConfigured: true);
        }, ct);
}
