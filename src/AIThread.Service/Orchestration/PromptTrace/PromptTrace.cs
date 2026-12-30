using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Orchestration;

// Opt-in, loopback-only capture of the model calls a real thread makes. Ring buffer in memory: it never
// touches disk, and each entry leaves when its node's window ends or when capture is cleared.
public sealed partial class PromptTrace(ISecretGuard secrets, TimeProvider clock) : IPromptTrace
{
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private const int MaxCallsPerNode = 12;
    private const int MaxMessageChars = 60_000;
    private const int MaxToolsChars = 20_000;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Entry> _nodes = [];

    private sealed class Entry(DateTimeOffset until)
    {
        public DateTimeOffset Until { get; } = until;
        public ITimer? Expiry { get; set; }
        public Queue<PromptTraceCallDto> Calls { get; } = new();
    }
}
