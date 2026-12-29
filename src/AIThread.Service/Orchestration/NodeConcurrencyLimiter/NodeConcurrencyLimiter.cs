using System.Collections.Concurrent;
using AIThread.Common.Entities;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Orchestration;

// ExecutionEngine can reserve the first call before preparing a task. NodeCaller releases it after that
// call; the engine's outer using also covers cancellation or failure before the call starts.
public sealed class NodeSlot : IDisposable
{
    private SemaphoreSlim? _semaphore;

    // Prepared edits do not reserve a model. A rejected precondition acquires one on normal fallback.
    internal NodeSlot(AiNode node) => Node = node;

    internal NodeSlot(AiNode node, SemaphoreSlim semaphore, TimeSpan queued)
    {
        Node = node;
        _semaphore = semaphore;
        Queued = queued;
    }

    public AiNode Node { get; }
    public TimeSpan Queued { get; }

    internal bool Holds(AiNode node) => _semaphore is not null && Node.Id == node.Id;

    public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
}

// Enforces AiNode.MaxConcurrency across every running thread (several projects can use the proxy at once).
public sealed partial class NodeConcurrencyLimiter : INodeConcurrencyLimiter
{
    private readonly ConcurrentDictionary<Guid, Gate> _gates = new();

    private sealed record Gate(int Capacity, SemaphoreSlim Semaphore);
}
