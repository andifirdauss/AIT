using AIThread.Service.Interfaces;
using static AIThread.Service.Discovery.IntegrationConfidence;

namespace AIThread.Service.Discovery;

public sealed partial class IntegrationAdvisor
{
    // First choice = the deterministic assessment. Additional choices let the analyst defer or resolve
    // a tie for individual review, never upgrade a name-only match or override conflicting host evidence.
    private static List<Choice> Choices(DiscoveryInput input)
    {
        var sites = input.Hint.Sites ?? [];
        var external = sites.Any(s => s.Kind == "external" && Mapped(s));
        var local = sites.Any(s => s.Kind == "internal" && Mapped(s));
        var matches = input.Candidates;
        var review = new Choice("review", null, "uncertain");
        if (external || local)
        {
            if (input.Team || matches.Length != 0 || external && local || local && sites.Any(s => s.Kind is not ("config" or "internal")))
                return [new("review", null, "conflict")];
            if (input.Partial) return [new("review", null, "partial")];
            if (external) return [new("external", null, "publicHost"), review];
            return [new("ignore", null, "internalConfig"), review];
        }
        if (matches.Length == 0 && !input.Team && input.Hint.Kind == "config" && sites.All(s => s.Kind == "config"))
            return [review];
        if (matches.Length == 0 || matches.All(m => !m.Available && m.ProjectId != null))
            return [new("unavailable", null, "missing"), review];
        if (matches.Length == 1 && matches[0].ProjectId == null) return [new("review", null, "folder")];
        if (input.Team && !matches.Any(m => m.Team)) return [new("review", null, "conflict")];
        if (matches.Length == 1 && matches[0].ProjectId is Guid id && CanConfirm(input, id))
            return [new("link", 1, "verifiedRoute"), review];

        var choices = new List<Choice>();
        if (matches.Length > 1) choices.Add(new("review", null, "ambiguous"));
        for (var i = 0; i < Math.Min(matches.Length, CandidateLimit); i++)
        {
            var candidate = matches[i];
            if (!Selectable(input, candidate)) continue;
            var shared = candidate.Contracts.Any(c => input.Hint.Contracts.Contains(c));
            var team = input.Team && candidate.Team;
            if (candidate.Identity && shared) choices.Add(new("link", i + 1, "partialContract"));
            else if (team && (shared || candidate.Identity)) choices.Add(new("link", i + 1, "teamMatch"));
            else if (matches.Length == 1 && shared) choices.Add(new("review", 1, "contractOnly"));
        }
        if (matches.Length == 1)
        {
            if (input.Partial || matches[0].Partial) choices.Add(new("review", null, "partial"));
            else choices.Add(review);
        }
        return choices;
    }
}
