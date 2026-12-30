using System.Collections.Concurrent;
using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Orchestration;

// Running threads and their cancellation handles (cancel button, dashboard "active" counter).
public sealed partial class ThreadRegistry : IThreadRegistry
{
    private sealed record Registration(CancellationTokenSource Cancellation, Func<ThreadTokenUsage?>? Usage = null);
    private readonly ConcurrentDictionary<Guid, Registration> _running = new();

    public int ActiveCount => _running.Count;
}
