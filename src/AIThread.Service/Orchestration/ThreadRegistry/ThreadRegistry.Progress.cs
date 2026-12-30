using AIThread.Service.Interfaces;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadRegistry
{
    ProgressState? IThreadRegistry.Progress(Guid threadId) =>
        _running.TryGetValue(threadId, out var run) ? run.Progress : null;
}
