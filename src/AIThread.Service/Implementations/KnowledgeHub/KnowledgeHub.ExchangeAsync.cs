using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Desktop;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private async Task ExchangeAsync(Session session, CancellationToken ct)
    {
        var (project, state, _) = session;
        var root = project.RootPath;
        var warning = state.BridgeWarning;
        state.BridgeWarning = null;
        try
        {
            if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0
                || !await HubFiles.IgnoredAsync(root, [HubFiles.Context, HubFiles.Schema, HubFiles.Inbox + "/"], ct))
                throw new IOException();
            var inbox = HubFiles.SafePath(root, HubFiles.Inbox);
            Directory.CreateDirectory(inbox);
            foreach (var file in Directory.EnumerateFiles(inbox, "*.json").Take(50))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var relative = HubFiles.Inbox + "/" + Path.GetFileName(file);
                    var path = HubFiles.SafePath(root, relative);
                    if (new FileInfo(path).Length > 64 * 1024 || !await HubFiles.IgnoredAsync(root, [relative], ct))
                        throw new IOException();
                    await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (input.Length > 64 * 1024) throw new IOException();
                    var request = await JsonSerializer.DeserializeAsync<HubReportRequest>(input, Json, ct) ?? throw new JsonException();
                    await RecordAsync(session, request, "inbox", ct);
                    // Acknowledge only once the proposal is durably in the review queue.
                    File.Delete(path);
                }
                catch (Exception ex) when (ex is JsonException or AppValidationException or IOException or UnauthorizedAccessException)
                {
                    state.BridgeWarning = Lang.T("Ada laporan inbox yang belum terbaca. Periksa format JSON, daftar file dan izin akses.",
                        "Some inbox reports could not be read. Check the JSON format, files and access permissions.");
                }
            }
            var context = await ReadAsync(session, "ait_get_context", null, ct);
            HubFiles.Write(root, HubFiles.Schema, HubFiles.SchemaText, state.Exports);
            HubFiles.Write(root, HubFiles.Context, context, state.Exports);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AppValidationException or System.Data.Common.DbException)
        {
            state.BridgeWarning = Lang.T("Pertukaran file tertahan. Periksa akses, tautan, pengecualian Git, dan perubahan manual di .aithread/context.",
                "File exchange blocked. Check access, links, Git exclusions and manual edits under .aithread/context.");
        }
        if (warning != state.BridgeWarning && state.BridgeWarning is not null)
            Notify(session, "warning", state.BridgeWarning);
        else Save(session);
    }
}
