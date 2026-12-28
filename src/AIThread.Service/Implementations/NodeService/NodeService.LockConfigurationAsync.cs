namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    private async Task<IDisposable> LockConfigurationAsync(CancellationToken cancellationToken)
    {
        await _configuration.WaitAsync(cancellationToken);
        return new Lease(_configuration);
    }
}
