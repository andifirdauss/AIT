using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    private static void LogRouting(ThreadRecorder recorder, string task, string mode, ExecutorKindDto evidence, AiNode node, string reason)
    {
        var candidate = evidence.Models.FirstOrDefault(m => m.NodeId == evidence.RecommendedNodeId);
        var recommendation = candidate is null ? "" : Lang.T(
            $" Saran: {candidate.Model} ({candidate.ComparedPassed}/{candidate.Compared} lolos pertama).",
            $" Recommendation: {candidate.Model} ({candidate.ComparedPassed}/{candidate.Compared} first passes).");
        var explanation = reason switch
        {
            "single" => Lang.T("hanya satu Executor aktif", "only one active executor"),
            "duplicate" => Lang.T("ada model aktif yang sama", "duplicate active models"),
            "sparse" => Lang.T("sampel sebanding belum cukup", "too few comparable samples"),
            "unknown" => Lang.T("jenis tugas belum dapat dibandingkan", "task kind not comparable"),
            "uncertain" => Lang.T("keunggulan belum meyakinkan", "uncertain advantage"),
            "conflict" => Lang.T("hasil pemeriksaan berbeda pendapat", "conflicting checks"),
            "health" => Lang.T("model yang disarankan tidak siap", "recommended model not ready"),
            "full" => Lang.T("slot model yang disarankan penuh", "recommended model at capacity"),
            "inactive" => Lang.T("node yang disarankan tidak aktif", "recommended node inactive"),
            _ when mode == ExecutorRoutingMode.Recommendation => Lang.T("saran saja", "recommendation only"),
            _ => Lang.T("unggul pada pemeriksaan pertama", "first-pass advantage")
        };
        var policy = mode == ExecutorRoutingMode.Adaptive && reason == "advantage"
            ? Lang.T("adaptif", "adaptive") : Lang.T("kapasitas", "capacity");
        var kind = evidence.Kind switch
        {
            "frontend" => Lang.T("antarmuka", "frontend"),
            "tests" => Lang.T("tes", "tests"),
            "other" => Lang.T("lainnya", "other"),
            "sql" => "SQL",
            _ => evidence.Kind
        };
        var strategy = mode == ExecutorRoutingMode.Adaptive ? Lang.T("Adaptif", "Adaptive") : Lang.T("Rekomendasi", "Recommendation");
        recorder.Log(ActivityLevel.Info, Lang.T(
            $"Executor {task} ({kind}, {strategy}): {node.Model} berdasarkan {policy} — {explanation}.{recommendation}",
            $"Executor {task} ({kind}, {strategy}): {node.Model} by {policy} — {explanation}.{recommendation}"));
    }
}
