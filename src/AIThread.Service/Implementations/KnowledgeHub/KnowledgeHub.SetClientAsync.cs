using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public async Task<HubClientStatusDto[]> SetClientAsync(string client, HubClientToggleRequest request, int port, CancellationToken ct)
    {
        if (!HubClients.IsKnown(client) || request.Mode is not ("knowledge" or "database"))
            throw new AppValidationException(Lang.T("Klien atau jenis koneksi tidak dikenal.", "Unknown client or connection mode."));
        await _policyGate.WaitAsync(ct);
        try
        {
            var previous = GetPolicy();
            if (previous.Revision == Guid.Empty && (await GetSettingsAsync(ct)).LegacyEnabled)
                throw new AppValidationException(Lang.T("Selesaikan pengaturan koneksi lama di Knowledge Hub terlebih dahulu.",
                    "Review legacy project connections in Knowledge Hub first."));
            var policy = previous with { Revision = Guid.NewGuid(), Port = port };
            if (request.Mode == "database")
                policy = policy with { DatabaseClients = Toggle(previous.DatabaseClients, client, request.Enabled) };
            else
            {
                // A single grant must not revive other previously-saved, inactive selections.
                var options = previous.Enabled ? previous.Options : ClearKnowledge(previous.Options);
                options = client switch
                {
                    "cursor" => options with { Cursor = request.Enabled },
                    "claude" => options with { Claude = request.Enabled },
                    "codex" => options with { Codex = request.Enabled },
                    "antigravity" => options with { Antigravity = request.Enabled },
                    _ => options with { CliKnowledge = Toggle(options.CliKnowledge, client, request.Enabled) }
                };
                var manualOnly = previous.Enabled && !HubClients.All.Any(value => HasKnowledge(previous.Options, value.Id));
                var knowledgeEnabled = manualOnly || options.Files || HubClients.All.Any(value => HasKnowledge(options, value.Id));
                policy = policy with { Enabled = knowledgeEnabled, Options = options };
            }
            Save(Path.Combine(_directory, "settings.json"), policy);
            await ApplyPolicyAsync(policy, ct);
            return ClientStatuses(policy);
        }
        finally { _policyGate.Release(); }

        static string[] Toggle(string[]? values, string client, bool enabled) => enabled
            ? (values ?? []).Append(client).Distinct(StringComparer.Ordinal).ToArray()
            : (values ?? []).Where(value => value != client).ToArray();
    }
}
