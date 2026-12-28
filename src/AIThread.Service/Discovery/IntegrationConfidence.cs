using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Discovery;

// Used both when presenting an assessment and after rescanning for a bulk confirmation.
// A second match (even a folder or an offline clone) makes the destination ambiguous.
public static class IntegrationConfidence
{
    public static bool CanConfirm(DiscoveryInput input, Guid targetId)
    {
        if (input.Partial || input.SourceId == Guid.Empty || input.Candidates is not [{ Identity: true, Partial: false } target] ||
            target.ProjectId != targetId || !Selectable(input, target) || input.Team && !target.Team ||
            input.Hint.Sites is not { Length: > 0 } sites || sites.Any(s => s.Kind is "internal" or "external"))
            return false;

        // A spec, a DTO or a route with the same path but a different verb is not an implementation.
        // Do not promote a partial match when a second endpoint for the same client is missing.
        var found = false;
        foreach (var contract in input.Hint.Contracts.Where(Http))
        {
            if (!sites.Any(s => s.Kind == "call" && s.Contract == contract && Mapped(s)) ||
                !target.Contracts.Contains(contract) ||
                !target.Providers.Any(s => s.Kind == "route" && s.Contract == contract && Mapped(s))) return false;
            found = true;
        }
        return found && sites.All(s => s.Kind != "call" || s.Contract is { } c && Http(c) && input.Hint.Contracts.Contains(c) && Mapped(s));
    }

    internal static bool Selectable(DiscoveryInput input, DiscoveryMatch target) =>
        target.Available && target.ProjectId is Guid id && id != Guid.Empty && id != input.SourceId;

    internal static bool Mapped(IntegrationSite site) => site.Line > 0 && !string.IsNullOrWhiteSpace(site.Path) &&
        !site.Path.Contains(':') && !site.Path.Any(char.IsControl) &&
        !site.Path.Split(['/', '\\']).Any(part => part is "" or "." or "..");

    internal static bool Http(string contract)
    {
        var separator = contract.IndexOf(' ');
        return separator > 0 && separator + 2 < contract.Length && contract[separator + 1] == '/' &&
            contract.AsSpan(0, separator) is "GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD" or "OPTIONS";
    }
}
