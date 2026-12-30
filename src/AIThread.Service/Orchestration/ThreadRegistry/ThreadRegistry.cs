using System.Collections.Concurrent;
using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using Microsoft.Extensions.Caching.Memory;

namespace AIThread.Service.Orchestration;

// Running threads and their cancellation handles (cancel button, dashboard "active" counter).
public sealed partial class ThreadRegistry : IThreadRegistry, IDisposable
{
    private sealed record Registration(CancellationTokenSource Cancellation, Func<ThreadTokenUsage?>? Usage = null)
    {
        public ProgressState Progress { get; } = new();
    }

    // A short rendezvous only. Once resolved, the CLI keeps the full thread id in its own session.
    private readonly MemoryCache _requests = new(new MemoryCacheOptions { SizeLimit = 4096 });
    private readonly ConcurrentDictionary<Guid, Registration> _running = new();

    public int ActiveCount => _running.Count;
}
