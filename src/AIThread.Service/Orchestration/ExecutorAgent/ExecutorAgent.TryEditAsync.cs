using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorAgent
{
    private async Task<EditAttempt> TryEditAsync(ExecutorJob job, string fullPath, TextFileState shown,
        ChatCompletionResult? result, IReadOnlyList<EditBlock>? held, CancellationToken cancellationToken)
    {
        if (result is null)
            return new(RecoveryCause.ContextLimit, "The provider rejected the input size.");

        var parsed = EditBlockParser.Parse(result.Content);
        if (parsed.IncompleteTail || result.FinishReason is "length" or "max_tokens" or "MAX_TOKENS")
        {
            // Never trust a complete-looking prefix on a length stop. A single clean unfinished tail can be
            // regenerated separately when the whole rejected output fits into the correction message. A second
            // truncation, malformed prefix, or changed target forces regeneration of the entire edit instead.
            var canResume = held is null && !job.Task.IsCreate && parsed.IncompleteTail && parsed.Blocks.Count > 0
                && parsed.Summary is null && result.Content.Length <= 4_000;
            return new(RecoveryCause.Truncated, Lang.T("Output edit terpotong.", "The edit output was cut off."),
                Held: canResume ? parsed.Blocks : null);
        }
        if (parsed.Blocks.Count == 0 || parsed.Errors.Count > 0)
        {
            if (parsed.Blocks.Count == 0 && ExecutorRecovery.MissingContext(result.Content))
                return new(RecoveryCause.MissingContext, "The previous reply requested more context instead of editing the target.");
            return new(RecoveryCause.Format, string.Join(" ", parsed.Errors));
        }

        if (held is not null)
        {
            if (parsed.Summary is null || parsed.Blocks.Any(block => held.Contains(block)))
                return new(RecoveryCause.Format, "The continuation repeated a held edit or lacked its final SUMMARY. Regenerate the whole task.");
            parsed = parsed with { Blocks = [.. held, .. parsed.Blocks] };
        }
        return await ApplyAsync(job, fullPath, parsed, cancellationToken, held is null ? null : shown);
    }
}
