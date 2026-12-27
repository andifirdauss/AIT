using System.Security.Cryptography;
using System.Text.Json;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private async Task<Checkpoint> ReadStateAsync(RepoProject project, CancellationToken cancellationToken)
    {
        var target = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            project.RootPath,
            Memory = memory.Connection with { Password = null },
            Business = business.Connection with { Password = null }
        })));
        var path = Path.Combine(_stateDirectory, $"{project.Id:N}.json");
        if (File.Exists(path))
        {
            await using var stream = File.OpenRead(path);
            var state = await JsonSerializer.DeserializeAsync<Checkpoint>(stream, cancellationToken: cancellationToken);
            if (state is not null && state.Key == project.Key && (state.Target is null || state.Target == target))
            {
                if ((state.Findings?.Any(f => f.FromTeam) == true
                    || state.Deep?.Observations.Any(o => o.Findings.Any(f => f.FromTeam)) == true
                    || state.Sample?.Observations.Any(o => o.Findings.Any(f => f.FromTeam)) == true)
                    && (!secrets.Enabled || policies?.Get(project.Id).UseShared != true))
                {
                    // Reanalyse locally after revocation. Never display or publish a previously cached team draft.
                    var local = state.Findings?.Where(f => !f.FromTeam).ToArray();
                    var keepDraft = local is { Length: > 0 } && state.Draft != null;
                    return state with { Commit = keepDraft ? state.Commit : null, Deep = null, Sample = null, Findings = local,
                        EvidencePolicy = null, Draft = keepDraft ? state.Draft! with { Policy = "revoked" } : null, UnchangedCount = 0 };
                }
                return state.Target is null ? state with { Target = target } : state;
            }
        }
        return new Checkpoint(project.Key, null, null, null, null, Target: target);
    }
}
