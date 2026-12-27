using System.Threading.Channels;
using AIThread.Common.DTOs;
using AIThread.Common.IO;
using AIThread.Data.Context;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class ScanQueue(IDbContextFactory<AIThreadDbContext> projects, IRepoMemoryService scans,
    TimeProvider clock, ILogger<ScanQueue> logger, string? stateDirectory = null) : IScanQueue
{
    private static readonly string DefaultDirectory = Path.Combine(AppStorage.Root, "scan-center");
    private readonly object _gate = new();
    // Admission order is the FIFO. Coalesce wakeups so canceled entries never accumulate behind a long scan.
    private readonly Channel<bool> _ready = Channel.CreateBounded<bool>(1);
    private List<Job> _jobs = Load(stateDirectory ?? DefaultDirectory, logger);
    private bool _shutdown;

    private sealed record Target(string RootPath, string Key);

    // Only the DTO is persisted. Project paths, language scope and cancellation live for one attempt only.
    private sealed class Job(ScanJobDto status, Target? target = null, string? language = null)
    {
        public ScanJobDto Status { get; set; } = status;
        public Target? Target { get; } = target;
        public string? Language { get; } = language;
        public CancellationTokenSource? Cancellation { get; set; }
        public Task? CancelCallbacks { get; set; }
    }
}
