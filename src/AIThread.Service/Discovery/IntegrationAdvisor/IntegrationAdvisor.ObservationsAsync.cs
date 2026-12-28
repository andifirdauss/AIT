using System.Text.Json;
using AIThread.Service.Interfaces;
using static AIThread.Service.Discovery.IntegrationConfidence;

namespace AIThread.Service.Discovery;

public sealed partial class IntegrationAdvisor
{
    private async Task<string> ObservationsAsync(DiscoveryInput input, List<Choice> choices, string? note, CancellationToken ct)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? Name(string value)
        {
            var label = DiscoveryClues.Label(value, secrets);
            if (label != null) names[label] = label;
            return label;
        }

        // Match opaque contract numbers locally. Even an endpoint may contain an identifier or a private path.
        var source = Name(input.SourceName);
        var hint = Name(input.Hint.Name);
        var sites = input.Hint.Sites ?? [];
        var contracts = input.Hint.Contracts.Distinct().OrderByDescending(Http).Take(20)
            .Select((value, i) => (Value: value, Id: i + 1)).ToArray();
        var candidates = input.Candidates.Take(CandidateLimit).Select((match, i) => new
        {
            number = i + 1, name = Name(match.Name), match.Identity, team = input.Team && match.Team,
            registered = match.ProjectId.HasValue, match.Available, match.Partial,
            matches = contracts.Where(c => match.Contracts.Contains(c.Value)).Select(c => c.Id),
            routes = contracts.Where(c => match.Providers.Any(s => s.Kind == "route" && s.Contract == c.Value && Mapped(s))).Select(c => c.Id),
            dtos = contracts.Where(c => match.Providers.Any(s => s.Kind == "dto" && s.Contract == c.Value && Mapped(s))).Select(c => c.Id)
        }).ToArray();
        var memoryClues = await MemoryCluesAsync(input, hint, names, ct);
        ct.ThrowIfCancellationRequested();
        return JsonSerializer.Serialize(new
        {
            source, hint, input.Partial, input.Team, candidateCount = input.Candidates.Length,
            signals = sites.Where(Mapped).Select(s => s.Kind).Where(k => k is "call" or "client" or "config" or "internal" or "external" or "spec" or "dto").Distinct(),
            contracts = contracts.Select(c => new
            {
                c.Id, method = Http(c.Value) ? c.Value[..c.Value.IndexOf(' ')] : null,
                call = sites.Any(s => s.Kind == "call" && s.Contract == c.Value && Mapped(s)),
                dto = sites.Any(s => s.Kind == "dto" && s.Contract == c.Value && Mapped(s))
            }),
            candidates, developerClues = DiscoveryClues.Extract(note, names, secrets), memoryClues, choices
        }, Json);
    }
}
