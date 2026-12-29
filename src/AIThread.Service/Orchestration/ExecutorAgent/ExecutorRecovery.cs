using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

internal enum RecoveryCause { Format, MissingContext, ContextLimit, Mismatch, Truncated, Placeholder, TargetConflict }
internal enum RecoveryContext { Normal, Expanded, Compact }
internal readonly record struct Correction(RecoveryContext Context, bool Escalate);

// Process-local, per ExecutorAgent. Keep only fixed-size fingerprints and strategies, never file names,
// excerpts, provider errors, rejected replies or secret placeholders. A hit cannot grant access to a node.
internal sealed class RecoveryMemory
{
    internal const int Capacity = 128;
    private readonly Dictionary<string, Correction> _strategies = [];
    private readonly Queue<string> _order = new();

    public static string? Pattern(ExecutorJob job, AiNode node, RecoveryCause cause) =>
        job.ProjectId is null || cause == RecoveryCause.Placeholder ? null : ThreadBenchmark.Fingerprint(new
        {
            job.ProjectId, node.Id, node.Model, node.MaxTokens, node.FallbackNodeId,
            Kind = ExecutorEvidence.Kind(job.Task.File), job.Task.IsCreate, cause
        });

    public Correction? Recall(string? key)
    {
        if (key is null) return null;
        lock (_strategies) return _strategies.TryGetValue(key, out var correction) ? correction : null;
    }

    public void Remember(string? key, Correction correction)
    {
        if (key is null) return;
        lock (_strategies)
        {
            if (!_strategies.ContainsKey(key))
            {
                if (_order.Count == Capacity) _strategies.Remove(_order.Dequeue());
                _order.Enqueue(key);
            }
            _strategies[key] = correction;
        }
    }
}

internal static class ExecutorRecovery
{
    // Only an explicit input-size rejection, not a timeout, permission failure, login or a generic HTTP 400.
    internal static bool ContextRejected(NineRouterException error) =>
        error.StatusCode is 400 or 413 or 422 && !error.IsProviderLoginRequired && !error.IsHealthBlocked &&
        (error.StatusCode == 413 || error.Message.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase)
        || error.Message.Contains("maximum context length", StringComparison.OrdinalIgnoreCase)
        || error.Message.Contains("context window exceeded", StringComparison.OrdinalIgnoreCase)
        || error.Message.Contains("prompt is too long", StringComparison.OrdinalIgnoreCase)
        || error.Message.Contains("too many input tokens", StringComparison.OrdinalIgnoreCase));

    internal static bool MissingContext(string reply) =>
        reply.Contains("need more context", StringComparison.OrdinalIgnoreCase)
        || reply.Contains("missing context", StringComparison.OrdinalIgnoreCase)
        || reply.Contains("insufficient context", StringComparison.OrdinalIgnoreCase)
        || reply.Contains("need to see", StringComparison.OrdinalIgnoreCase)
        || reply.Contains("need the full file", StringComparison.OrdinalIgnoreCase)
        || reply.Contains("not enough context", StringComparison.OrdinalIgnoreCase)
        || reply.Contains("butuh konteks", StringComparison.OrdinalIgnoreCase)
        || reply.Contains("perlu konteks", StringComparison.OrdinalIgnoreCase);

    internal static RecoveryContext ContextFor(RecoveryCause cause, RecoveryContext current, Correction? previous) => cause switch
    {
        RecoveryCause.ContextLimit => RecoveryContext.Compact,
        RecoveryCause.MissingContext or RecoveryCause.Mismatch when current != RecoveryContext.Compact => RecoveryContext.Expanded,
        _ when current == RecoveryContext.Normal => previous?.Context ?? current,
        _ => current
    };

    internal static string Feedback(RecoveryCause cause, string error, int heldBlocks)
    {
        if (cause == RecoveryCause.TargetConflict) return "The planned action conflicts with the current target. Nothing was written.";
        var detail = cause == RecoveryCause.Truncated ? "The edit output was cut off." : PlannerToolRunner.Limit(error, 1_000);
        var instruction = cause switch
        {
            RecoveryCause.Mismatch or RecoveryCause.Placeholder =>
                "Your edit could not be applied. Copy unique SEARCH lines verbatim from the latest target; include surrounding lines to disambiguate. Rebuild the entire edit, not just the failed block.",
            RecoveryCause.MissingContext =>
                "Recheck the current target, shared contract, and available reference excerpts. Only the target is writable. Do not invent names or request access to more files.",
            RecoveryCause.ContextLimit =>
                "The input exceeded the context window. Use this shorter task, its exact contract and the focused target. Return the entire edit.",
            RecoveryCause.Truncated when heldBlocks > 0 =>
                $"AIT is holding the first {heldBlocks} complete block(s) in memory. Restart the unfinished block from its SEARCH marker and return ONLY it and any remaining blocks. Keep SEARCH and REPLACE small. AIT will validate all blocks together.",
            RecoveryCause.Truncated =>
                "Start the entire edit again. Use the smallest unique SEARCH sections and concise replacements. Do not omit required changes or output unchanged code unnecessarily.",
            _ => "Your reply could not be read as an edit. Do not use prose, Markdown fences or unified diffs. Put each marker on its own line."
        };
        return $"""
            {instruction} Nothing was written.
            {detail}

            Respond with only edit blocks in exactly this form, then one SUMMARY line:
            <<<<<<< SEARCH
            exact lines copied from the current file (empty only for a new file)
            =======
            the new lines
            >>>>>>> REPLACE
            SUMMARY: one sentence
            """;
    }

    internal static string Reason(RecoveryCause cause) => cause switch
    {
        RecoveryCause.Truncated => Lang.T("output terpotong", "truncated output"),
        RecoveryCause.ContextLimit => Lang.T("batas konteks terlampaui", "context limit exceeded"),
        RecoveryCause.MissingContext => Lang.T("konteks kurang", "missing context"),
        RecoveryCause.Mismatch => Lang.T("SEARCH tidak cocok", "SEARCH mismatch"),
        _ => Lang.T("format edit tidak valid", "invalid edit format")
    };
}
