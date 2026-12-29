using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<string> ToolAsync(Guid projectId, string source, string name, JsonElement arguments, CancellationToken ct) =>
        DesktopRequestAsync(projectId, source, name, async (session, access) =>
        {
            if (arguments.ValueKind != JsonValueKind.Object)
                throw new AppValidationException(Lang.T("Argumen harus berupa objek JSON.", "Arguments must be a JSON object."));
            if (name is "ait_list_databases" or "ait_list_database_tables" or "ait_describe_database_table" or
                "ait_profile_database_column" or "ait_sample_database")
            {
                if (!access.Database)
                    throw new AppValidationException(Lang.T("Database Hub belum aktif untuk klien ini.", "Database Hub is not enabled for this client."));
                return await DatabaseHubTools.RunAsync(name, arguments, await projectDatabases.GetTargetsAsync(projectId, ct), databaseQueries, ct);
            }
            if (!access.Knowledge)
                throw new AppValidationException(Lang.T("Knowledge Hub belum aktif untuk klien ini.", "Knowledge Hub is not enabled for this client."));
            if (name == "prompt_start" && source == "cursor")
            {
                Notify(session, "prompt", Lang.T("Cursor mulai mengirim prompt.", "Cursor started submitting a prompt."));
                if (session.State.Options.AutoRefresh) await PrepareAsync(session, ct);
                return "OK";
            }
            if (name is "ait_save_memory" or "ait_report_change" or "ait_propose_business_update")
            {
                HubReportRequest request;
                try { request = arguments.Deserialize<HubReportRequest>(Json)!; }
                catch (JsonException) { throw new AppValidationException(Lang.T("Format laporan tidak valid.", "Invalid report format.")); }
                var report = await RecordAsync(session, request with { Business = name == "ait_propose_business_update" || request.Business }, source, ct);
                if (session.State.Options.AutoRefresh) await PrepareAsync(session, ct);
                return Lang.T($"{report.Id}: {report.Status}. Hanya developer yang dapat menyetujui usulan di AIT.",
                    $"{report.Id}: {report.Status}. Only the developer can approve a proposal in AIT.");
            }
            if (name is not ("ait_get_context" or "ait_search_memory" or "ait_get_business_rules" or "ait_get_code_map" or "ait_get_change_history" or "ait_get_tests" or "ait_pending_changes"))
                throw new AppValidationException(Lang.T("Tool tidak diizinkan.", "Tool not allowed."));
            var client = source switch
            {
                "cursor" => "Cursor",
                "codex" => "Codex Desktop",
                "antigravity" => "Antigravity Desktop",
                _ => HubClients.All.First(c => c.Id == source).Name
            };
            Notify(session, "context", Lang.T($"{client} meminta konteks AIT.", $"{client} requested AIT context."));
            var query = arguments.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() : null;
            var text = await ReadAsync(session, name, query, ct);
            if (discovery == null || name is not ("ait_get_context" or "ait_search_memory")) return text;
            // Link permissions are evaluated per request; never cache or export another project's memory.
            var limit = session.State.Options.DesktopBudgetTokens * 4;
            if (text.Length + 100 >= limit) return text;
            var related = await discovery.ContextAsync(projectId, session.Project.ProjectKey, query, memory, ct);
            return related.Length == 0 ? text : Clip(text + "\n" + Mask(related), limit);
        }, ct);
}
