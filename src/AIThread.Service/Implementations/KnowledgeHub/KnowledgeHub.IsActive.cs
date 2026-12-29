namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private bool IsActive(State state)
    {
        if (!state.Enabled) return false;
        var policy = GetPolicy();
        return state.PolicyRevision == policy.Revision && (policy.Revision == Guid.Empty || policy.Enabled);
    }
}
