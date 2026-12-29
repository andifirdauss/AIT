using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private async Task<PlannerToolOutcome> RunCodeLookupAsync(string tool, WorkspaceScope scope, JsonObject args, JsonObject shown,
        ThreadRecorder recorder, CancellationToken cancellationToken)
    {
        var timing = new CodeLookupTiming();
        var started = Stopwatch.GetTimestamp();
        var outcome = Lang.T("gagal", "failed");
        try
        {
            var result = tool == PlannerTools.FindCalls
                ? await FindCallsAsync(scope, args, timing, cancellationToken)
                : await FindReferencesAsync(scope, args, timing, cancellationToken);
            outcome = result.StartsWith("Error:", StringComparison.Ordinal) ? Lang.T("ditolak", "rejected")
                : timing.SemanticTimedOut ? Lang.T("Roslyn timeout, pakai pencarian non-semantik", "Roslyn timed out, used non-semantic search")
                : timing.Fallback is not null ? timing.SemanticAttempted
                    ? Lang.T("binding tidak tersedia, pakai pencarian non-semantik", "binding unavailable, used non-semantic search")
                    : Lang.T("pencarian non-semantik", "non-semantic search")
                : Lang.T("semantik", "semantic");
            return Looked(tool, shown, recorder, secrets.RedactFile(string.Empty, result, Security.SecretPolicy.Load(scope.Root).Keys));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = Lang.T("dibatalkan", "cancelled");
            throw;
        }
        finally
        {
            var elapsed = Milliseconds(Stopwatch.GetElapsedTime(started));
            var queue = Milliseconds(timing.Queue);
            var loadQueue = Milliseconds(timing.LoadQueue);
            var load = Milliseconds(timing.Load);
            var refresh = Milliseconds(timing.Refresh);
            var search = Milliseconds(timing.SymbolSearch);
            var fallback = Milliseconds(timing.Fallback);
            // Keep timing out of the model response and omit query text, paths and result content.
            recorder.Log(ActivityLevel.Info, Lang.T(
                $"{tool} · pencarian kode · {outcome} · total {elapsed} · antre solusi {queue} · antre MSBuild {loadQueue} · muat solusi {load} ({timing.LoadAttempts} percobaan, {timing.CacheEvictions} eviksi cache) · perbarui snapshot {refresh} ({timing.CacheHits} cache hit) · cari simbol {search} · pencarian non-semantik {fallback}",
                $"{tool} · code lookup · {outcome} · total {elapsed} · solution queue {queue} · MSBuild queue {loadQueue} · solution load {load} ({timing.LoadAttempts} attempts, {timing.CacheEvictions} cache evictions) · snapshot refresh {refresh} ({timing.CacheHits} cache hits) · symbol search {search} · non-semantic search {fallback}"));
        }

        static string Milliseconds(TimeSpan? duration) => duration is { } value
            ? value.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms"
            : "–";
    }
}
