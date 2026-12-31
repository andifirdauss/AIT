using AIThread.Service.Models;

namespace AIThread.Service.Approvals;

public sealed partial class PendingApprovalStore
{
    public PendingPublish? FindNative(string sessionId, Guid projectId, NativeChoiceClient client, string toolUseId) =>
        _bySession.TryGetValue(sessionId, out var pending) && pending.ProjectId == projectId &&
        pending.NativeChoice is { IsApproval: true } choice && choice.Client == client && choice.ToolUseId == toolUseId &&
        pending.ExpiresAt > timeProvider.GetUtcNow().UtcDateTime ? pending : null;
}
