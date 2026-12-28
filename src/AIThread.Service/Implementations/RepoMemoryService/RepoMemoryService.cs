using System.Collections.Concurrent;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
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
    TimeProvider clock, ILogger<RepoMemoryService> logger, string? stateDirectory = null, IRepositoryDiscovery? discovery = null,
    ILearningPolicyStore? policies = null, IKnowledgeReviewer? reviewer = null, IKnowledgeReminder? reminder = null,
    ISharedKnowledge? shared = null, ISidebarActivity? sidebar = null)
    : IRepoMemoryService, IBackgroundLearning
{
    private static readonly TimeSpan OfferInterval = TimeSpan.FromHours(8);
    private readonly string _stateDirectory = stateDirectory ?? Path.Combine(AppStorage.Root, "repo-memory");
    private readonly ConcurrentDictionary<Guid, ScanSlot> _slots = new();

    private sealed class ScanSlot
    {
        public SemaphoreSlim StateLock { get; } = new(1, 1);
        public CancellationTokenSource? Background;
        public TaskCompletionSource? Finished;
        public int Scanning; // 0 = idle; one atomic owner for both scan modes.
    }

    private const string SharedAnalyzer = "ait-repo-evidence-v1";
    private const int QuickScan = 1;
    private const int DeepScan = 2;
    private const int Reviewing = 3;
    private static AppValidationException DraftOpen => new(Lang.T("Selesaikan tinjauan draf sebelum memindai lagi.", "Finish reviewing the draft before scanning again."));
    private static AppValidationException DraftChanged => new(Lang.T("Draf, sumber, atau isi saat ini berubah. Muat ulang tinjauan.", "The draft, source or current content changed. Reload the review."));
    private static AppValidationException ScanBusy => new(Lang.T("Pemindaian repo ini sedang berjalan.", "This repository scan is already running."));

    private sealed record RepoProject(Guid Id, string Name, string RootPath, string Key, ProjectKeySource KeySource);
    private sealed record Checkpoint(string Key, string? Commit, string? Ref, DateTime? ScannedAt, DateTime? LastOfferAt,
        IReadOnlyList<RepoMemoryFindingState>? Findings = null, DeepProgress? Deep = null, string? Target = null,
        Draft? Draft = null, DeepProgress? Sample = null, string? EvidencePolicy = null, bool LastDeep = false,
        int UnchangedCount = 0, Snapshot? TechnicalOnly = null);
    private sealed record Draft(Guid Id, string Language, int Inspected, int Eligible, bool Deep, string Policy);
    private sealed record DeepProgress(Snapshot Snapshot, int Eligible, Dictionary<string, string> Processed,
        List<Observation> Observations, HashSet<string> Skipped, int Reused, string Policy,
        string[] ReusableModules, bool Published = false, bool Complete = false, PartialBatch? Partial = null)
    {
        public int Reused { get; set; } = Reused;
    }
    private sealed record PartialBatch(string[] Files, int Completed, List<Observation> Observations);
    private sealed record RepoMemoryFindingState(Guid Id, string Text, string File, int Line, string Commit, string Model,
        string Confidence, string State = "pending", string Module = "", bool Removal = false, string? EvidenceKey = null,
        string? Reason = null, bool Verified = false, bool FromTeam = false);
    private sealed record Publication(RepoDraftDto Dto, Inspection Inspection, List<ModuleChange> Changes);
    private sealed record ModuleChange(Guid Id, RepoDraftModuleDto Preview, LongMemory? Row, BusinessPage? Page);
    private sealed record Snapshot(string Commit, string Ref);
    private sealed record Inspection(Snapshot? Snapshot, string? BlockedReason);
    private sealed record SourceFile(string Path, string Blob, int Size, MemoryLayer? Layer);
    private sealed record Evidence(SourceFile File, string Text, int FirstLine, int LastLine);
    private sealed record Observation(string Module, IReadOnlyList<SourceFile> Sources,
        IReadOnlyList<RepoMemoryFindingState> Findings);

    private static string LocalCheckoutRequired => Lang.T(
        "Pemindaian tertahan: folder, commit HEAD, atau objek Git belum tersedia secara lokal. Periksa lokasi proyek dan Git. Jika perlu, sambungkan VPN perusahaan, lalu clone atau sinkronkan repo ke komputer ini dan periksa lagi.",
        "Scan blocked: the local folder, HEAD commit or Git objects are unavailable. Check the project path and Git. If needed, connect to your company VPN, then clone or sync the repository locally and recheck.");
}
