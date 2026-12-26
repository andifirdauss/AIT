using AIThread.Common.Localization;
using AIThread.Common.Memory;
using AIThread.Service.Memory;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private async Task<string> ImpactReportAsync(PlannerInput input, CancellationToken cancellationToken)
    {
        var key = input.Project.Key;
        // Opening a unit test session can discover tests and trigger model-backed mapping. An impact-only
        // report reads the existing catalog instead, even when automatic execution is disabled.
        if (input.UnitTests is null && !string.IsNullOrEmpty(key))
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                input = input with { ImpactTests = await testCatalog.ListAsync(key, limit.Token) };
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Test catalog unavailable for impact analysis of {ProjectId}.", input.Project.ProjectId);
            }
        }
        if (!string.IsNullOrEmpty(key) && input.Files is not { Count: > 0 } && input.CodeMap is not { Count: > 0 }
            && CodeMapHeuristics.References(input.Request.Prompt).Paths.Count == 0)
        {
            try
            {
                var registry = await modules.ListAsync(key, cancellationToken: cancellationToken);
                var matches = MemoryRanker.DetectModules(registry, MemoryLabels.Tokens(input.Request.Prompt));
                var hits = new List<CodeMapHit>();
                foreach (var module in matches.Take(3))
                    foreach (var e in await codeMapper.ListAsync(key, null, module, 8, cancellationToken))
                        if (input.Scope.TryResolve(e.Path, out var full, out _) && !input.Scope.IsIgnoredPath(e.Path) && File.Exists(full))
                            hits.Add(new CodeMapHit(e.Path, e.Module, e.Layer, e.Area, e.Source));
                if (hits.Count > 0) input = input with { CodeMap = hits, Files = hits.Select(h => h.Path).ToList() };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Module catalog unavailable for impact analysis of {ProjectId}.", input.Project.ProjectId);
            }
        }

        try
        {
            return secrets.Redact(await ImpactAnalysis.BuildAsync(input, codeStructure, dbFactory, cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Impact analysis unavailable for {ProjectId}.", input.Project.ProjectId);
            return Lang.T("Analisis dampak tidak tersedia. Periksa pemanggil dan test secara manual sebelum mengubah kode.",
                "Impact analysis unavailable. Check callers and tests manually before editing code.");
        }
    }
}
