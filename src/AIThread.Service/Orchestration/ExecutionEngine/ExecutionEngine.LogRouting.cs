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
        var recommendation = candidate is null ? "" : Lang.T($" Saran: {candidate.Model}.", $" Recommendation: {candidate.Model}.");
        var sample = candidate ?? evidence.Models.FirstOrDefault(m => m.NodeId == node.Id);
        if (sample is { Threads: > 0 })
        {
            var time = sample.MeanDurationMs is { } ms ? $", {ms} ms" : "";
            var tokens = sample.MeanTokens is { } count ? Lang.T($", {count} token", $", {count} tokens") : "";
            recommendation += Lang.T(
                $" {sample.Threads} thread: {sample.ComparedPassed}/{sample.Compared} lolos pertama, {sample.Corrected} koreksi, {sample.RolledBack} rollback{time}{tokens}.",
                $" {sample.Threads} threads: {sample.ComparedPassed}/{sample.Compared} first passes, {sample.Corrected} corrected, {sample.RolledBack} rolled back{time}{tokens}.");
        }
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
            "finishEstimate" => Lang.T("estimasi selesai lebih cepat pada tugas sebanding", "shorter estimated completion on comparable tasks"),
            "tokens" => Lang.T("lebih hemat token pada tugas sebanding", "lower token usage on comparable tasks"),
            "rollback" => Lang.T("model unggulan lebih sering di-rollback", "leader has more rollbacks"),
            "corrections" => Lang.T("model unggulan lebih sering perlu koreksi", "leader needs more corrections"),
            "fewerCorrections" => Lang.T("lebih jarang perlu koreksi pada tugas sebanding", "fewer corrections on comparable tasks"),
            "profile" => Lang.T("belum ada bukti untuk profil tugas ini", "no evidence for this task profile"),
            _ when mode == ExecutorRoutingMode.Recommendation => Lang.T("saran saja", "recommendation only"),
            _ => Lang.T("unggul pada pemeriksaan pertama", "first-pass advantage")
        };
        var policy = mode == ExecutorRoutingMode.Adaptive && reason is "advantage" or "finishEstimate" or "tokens" or "fewerCorrections"
            ? Lang.T("adaptif", "adaptive") : Lang.T("kapasitas", "capacity");
        var kind = evidence.Kind switch
        {
            "frontend" => Lang.T("antarmuka", "frontend"),
            "tests" => Lang.T("tes", "tests"),
            "other" => Lang.T("lainnya", "other"),
            "sql" => "SQL",
            _ => evidence.Kind
        };
        if (evidence.Profile is { } profile)
        {
            var action = profile.Action == PlanTask.Create ? Lang.T("buat", "create") : Lang.T("ubah", "edit");
            var complexity = profile.Complexity switch
            {
                "complex" => Lang.T("kompleks", "complex"),
                "standard" => Lang.T("sedang", "standard"),
                _ => Lang.T("sederhana", "simple")
            };
            var language = profile.Language == "unknown" ? Lang.T("tidak dikenal", "unknown") : profile.Language;
            var stack = profile.Stack == profile.Language ? "" : $"/{profile.Stack}";
            kind += $", {language}{stack}, {action}, {complexity}";
        }
        var strategy = mode == ExecutorRoutingMode.Adaptive ? Lang.T("Adaptif", "Adaptive") : Lang.T("Rekomendasi", "Recommendation");
        recorder.Log(ActivityLevel.Info, Lang.T(
            $"Executor {task} ({kind}, {strategy}): {node.Model} berdasarkan {policy} — {explanation}.{recommendation}",
            $"Executor {task} ({kind}, {strategy}): {node.Model} by {policy} — {explanation}.{recommendation}"));
    }
}
