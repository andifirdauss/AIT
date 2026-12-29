using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public async Task<HubSettingsDto> ConfigureAsync(HubSettingsRequest request, int port, CancellationToken ct)
    {
        var options = request.Options;
        if (options.DesktopBudgetTokens is < 256 or > 12000 || options.FileBudgetChars is < 1024 or > 120000)
            throw new AppValidationException(Lang.T("Batas konteks: 256–12000 token desktop dan 1024–120000 karakter file.",
                "Context limits: 256–12000 desktop tokens and 1024–120000 file characters."));
        await _policyGate.WaitAsync(ct);
        try
        {
            var previous = GetPolicy();
            if (request.PreserveClients)
            {
                var clients = previous.Enabled ? previous.Options : ClearKnowledge(previous.Options);
                options = options with { Cursor = clients.Cursor, Claude = clients.Claude, Codex = clients.Codex,
                    Antigravity = clients.Antigravity, CliKnowledge = clients.CliKnowledge };
            }
            var policy = new Policy(Guid.NewGuid(), request.Enabled, options, port, previous.DatabaseClients);
            // Revoke stale desktop grants before editing client files.
            Save(Path.Combine(_directory, "settings.json"), policy);
            await ApplyPolicyAsync(policy, ct);
            return new HubSettingsDto(policy.Enabled, policy.Options, false);
        }
        finally { _policyGate.Release(); }
    }
}
