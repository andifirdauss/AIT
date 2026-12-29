namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static bool IsProvisioned(State state, Policy policy) => state.Enabled && state.PolicyRevision == policy.Revision &&
        (policy.Revision == Guid.Empty || policy.HasAccess);
}
