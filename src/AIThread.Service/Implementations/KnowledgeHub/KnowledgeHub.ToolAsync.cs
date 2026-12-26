using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<string> ToolAsync(Guid projectId, string source, string name, JsonElement arguments, CancellationToken ct) =>
        WithProjectAsync(projectId, true, async session =>
        {
            RequireClient(session, source);
            if (arguments.ValueKind != JsonValueKind.Object)
                throw new AppValidationException(Lang.T("Argumen harus berupa objek JSON.", "Arguments must be a JSON object."));
            if (name == "prompt_start" && source == "cursor")
            {
                Notify(session, "prompt", Lang.T("Cursor mulai mengirim prompt.", "Cursor started submitting a prompt."));
                return "OK";
            }
            if (name is "ait_save_memory" or "ait_report_change" or "ait_propose_business_update")
            {
                HubReportRequest request;
                try { request = arguments.Deserialize<HubReportRequest>(Json)!; }
                catch (JsonException) { throw new AppValidationException(Lang.T("Format laporan tidak valid.", "Invalid report format.")); }
                var report = await RecordAsync(session, request with { Business = name == "ait_propose_business_update" || request.Business }, source, ct);
                return $"{report.Id}: {report.Status}. Only the developer can approve a proposal in AIT.";
            }
            if (name is not ("ait_get_context" or "ait_search_memory" or "ait_get_business_rules" or "ait_get_code_map" or "ait_get_change_history" or "ait_get_tests" or "ait_pending_changes"))
                throw new AppValidationException(Lang.T("Tool tidak diizinkan.", "Tool not allowed."));
            var client = source switch { "cursor" => "Cursor", "codex" => "Codex Desktop", _ => "Claude Desktop" };
            Notify(session, "context", Lang.T($"{client} meminta konteks AIT.", $"{client} requested AIT context."));
            var query = arguments.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() : null;
            return await ReadAsync(session, name, query, ct);
        }, ct);
}
