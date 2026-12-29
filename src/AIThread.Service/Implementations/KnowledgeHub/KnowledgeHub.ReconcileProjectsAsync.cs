namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public async Task ReconcileProjectsAsync(CancellationToken ct)
    {
        await _policyGate.WaitAsync(ct);
        try { await ApplyPolicyAsync(GetPolicy(), ct); }
        finally { _policyGate.Release(); }
    }
}
