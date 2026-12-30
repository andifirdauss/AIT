namespace AIThread.Service.Orchestration;

public sealed partial class ThreadRegistry
{
    public void Dispose() => _requests.Dispose();
}
