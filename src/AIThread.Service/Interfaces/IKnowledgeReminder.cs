namespace AIThread.Service.Interfaces;

public interface IKnowledgeReminder
{
    Task<bool> TryClaimAsync(CancellationToken cancellationToken);
}
