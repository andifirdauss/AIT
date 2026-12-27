using System.Collections.Concurrent;
using AIThread.Common.Enums;
using AIThread.Common.IO;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService(IDbContextFactory<AIThreadDbContext> projects, LongMemoryStore memory,
    BusinessMemoryStore business, IBusinessPageStore pages, IModuleRegistry modules, IMemoryAi ai, ISecretGuard secrets,
    TimeProvider clock, ILogger<RepoMemoryService> logger, string? stateDirectory = null, IRepositoryDiscovery? discovery = null) : IRepoMemoryService
{
    private static readonly TimeSpan OfferInterval = TimeSpan.FromHours(8);
    private readonly string _stateDirectory = stateDirectory ?? Path.Combine(AppStorage.Root, "repo-memory");
    private readonly ConcurrentDictionary<Guid, ScanSlot> _slots = new();

    private sealed class ScanSlot
    {
        public SemaphoreSlim StateLock { get; } = new(1, 1);
        public int Scanning; // 0 = idle; one atomic owner for both scan modes.
    }

    private const int QuickScan = 1;
    private const int DeepScan = 2;
    private static AppValidationException ScanBusy => new(Lang.T("Pemindaian repo ini sedang berjalan.", "This repository scan is already running."));

    private sealed record RepoProject(Guid Id, string Name, string RootPath, string Key, ProjectKeySource KeySource);
    private sealed record Checkpoint(string Key, string? Commit, string? Ref, DateTime? ScannedAt, DateTime? LastOfferAt,
        IReadOnlyList<RepoMemoryFindingState>? Findings = null, DeepProgress? Deep = null, string? Target = null);
    private sealed record DeepProgress(Snapshot Snapshot, int Eligible, Dictionary<string, string> Processed,
        List<Observation> Observations, HashSet<string> Skipped, int Reused, string Policy,
        string[] ReusableModules, bool Published = false);
    private sealed record RepoMemoryFindingState(Guid Id, string Text, string File, int Line, string Commit, string Model,
        string Confidence, string State = "pending");
    private sealed record Snapshot(string Commit, string Ref);
    private sealed record Inspection(Snapshot? Snapshot, string? BlockedReason);
    private sealed record SourceFile(string Path, string Blob, int Size, MemoryLayer? Layer);
    private sealed record Evidence(SourceFile File, string Text, int FirstLine, int LastLine);
    private sealed record Observation(string Module, string Summary, string Content, IReadOnlyList<SourceFile> Sources,
        IReadOnlyList<RepoMemoryFindingState> Findings);

    private static string LocalCheckoutRequired => Lang.T(
        "Pemindaian tertahan: folder, commit HEAD, atau objek Git belum tersedia secara lokal. Periksa lokasi proyek dan Git. Jika perlu, sambungkan VPN perusahaan, lalu clone atau sinkronkan repo ke komputer ini dan periksa lagi.",
        "Scan blocked: the local folder, HEAD commit or Git objects are unavailable. Check the project path and Git. If needed, connect to your company VPN, then clone or sync the repository locally and recheck.");
}
