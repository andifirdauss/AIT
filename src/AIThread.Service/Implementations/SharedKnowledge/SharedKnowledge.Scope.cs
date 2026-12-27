using System.Text.Json;
using AIThread.Data.Memory;

namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    // The tuple is opaque in storage. Neither provider collation nor delimiter characters can collapse two scopes.
    private static string? Scope(string projectKey, string policy, string analyzer) =>
        RepositoryRegistry.IsKey(projectKey) && !string.IsNullOrWhiteSpace(policy) && !string.IsNullOrWhiteSpace(analyzer)
            ? ProjectPrefix(projectKey) + Hash(JsonSerializer.Serialize(new[] { projectKey, policy, analyzer }))[..32] : null;
}
