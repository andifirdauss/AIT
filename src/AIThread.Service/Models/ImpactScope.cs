namespace AIThread.Service.Models;

// Server only: roots and project keys never go to the browser. Registered roots are scan boundaries, not grants.
public sealed record ImpactProject(Guid Id, string Name, string Key, string Root);
public sealed record ImpactScope(ImpactProject Source, ImpactProject[] Linked, string[] Unavailable, string[] Boundaries);
