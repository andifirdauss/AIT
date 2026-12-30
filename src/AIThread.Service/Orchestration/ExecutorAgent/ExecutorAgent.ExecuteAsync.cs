using System.Text.Json.Nodes;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorAgent
{
    public async Task<ExecutorOutcome> ExecuteAsync(ExecutorJob job, CancellationToken cancellationToken)
    {
        job.UsedPreparedReply = false;
        cancellationToken.ThrowIfCancellationRequested();
        if (!job.Scope.TryResolveForWrite(job.Task.File, out var fullPath, out var pathError))
            return new ExecutorOutcome(false, null, null, pathError, 0, 0);
        if (job.Plan.Direct && !CallSiteSearch.IsReadable(job.Scope, fullPath))
            return new ExecutorOutcome(false, null, null, Lang.T("Target edit langsung tidak lagi tersedia di proyek.", "The direct edit target is no longer available in the project."), 0, 0);

        // Prepared work has no model budget of its own. Never trust a stale snapshot, partial parse or unknown
        // placeholder. An unsuccessful preparation does not become model feedback or consume a correction.
        if (job is { PreparedReply: { } prepared, PreparedState: { } expected })
        {
            var edit = EditBlockParser.Parse(prepared);
            if (edit.Errors.Count == 0 && edit.Blocks.Count > 0)
            {
                var applied = await ApplyAsync(job, fullPath, edit, cancellationToken, expected);
                if (applied.Outcome is { } done)
                {
                    job.UsedPreparedReply = true;
                    return done;
                }
            }
        }

        var shownState = await TextFileIo.ReadAsync(fullPath, cancellationToken);
        var node = job.InitialSlot.Node;
        var promptNode = node.Id;
        var taskMessage = await BuildTaskMessageAsync(job, shownState, cancellationToken);
        var messages = new JsonArray
        {
            ChatMessages.System(await prompts.BuildAsync(AgentPrompts.Executor, node, cancellationToken)),
            ChatMessages.User(taskMessage)
        };
        var attempts = new List<ExecutorAttempt>();
        var tokens = 0;
        var maxAttempts = 1 + Math.Max(0, job.MaxRetries);
        var context = RecoveryContext.Normal;
        var failedNode = Guid.Empty;
        var consecutive = 0;
        var escalated = false;
        string? pattern = null;
        Correction strategy = default;
        IReadOnlyList<EditBlock>? held = null;
        string? lastError = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await job.OnAttempt(attempt);
            var streamed = false;
            ChatCompletionResult? result = null;
            try
            {
                var reply = await caller.ChatAsync(node, async candidate =>
                {
                    node = candidate;
                    if (candidate.Id != promptNode)
                    {
                        messages[0] = ChatMessages.System(await prompts.BuildAsync(AgentPrompts.Executor, candidate, cancellationToken));
                        promptNode = candidate.Id;
                    }
                    return new ChatCompletionRequest
                    {
                        Model = candidate.Model,
                        Messages = messages,
                        Temperature = candidate.Temperature ?? 0.1,
                        MaxTokens = candidate.MaxTokens,
                        PromptCacheKey = job.CacheKey
                    };
                }, cancellationToken, delta =>
                {
                    streamed = true;
                    return job.OnOutput(delta);
                }, job.OnSwitch, initialSlot: attempt == 1 && job.InitialSlot.Holds(node) ? job.InitialSlot : null,
                    isCorrection: attempt > 1);
                node = reply.Node;
                result = reply.Result;
                tokens += result.TotalTokens;
            }
            catch (NineRouterException ex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (streamed || attempt == maxAttempts || context == RecoveryContext.Compact || !ExecutorRecovery.ContextRejected(ex))
                    return new ExecutorOutcome(false, null, null, ex.Message, tokens, attempt);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (result is not null && (result.ToolCalls.Count > 0 || result.FinishReason is not
                (null or "stop" or "STOP" or "end_turn" or "stop_sequence" or "length" or "max_tokens" or "MAX_TOKENS")))
                return new ExecutorOutcome(false, null, null, Lang.T("Respons model tidak dapat digunakan sebagai edit.",
                    "The model response cannot be used as an edit."), tokens, attempt);

            var rejected = await TryEditAsync(job, fullPath, shownState, result, held, cancellationToken);
            if (rejected.Outcome is { } done)
            {
                _recovery.Remember(pattern, strategy);
                return done with { Tokens = tokens, Attempts = attempt };
            }

            cancellationToken.ThrowIfCancellationRequested();
            lastError = rejected.Error;
            var cause = rejected.Cause;
            var retry = attempt < maxAttempts && cause != RecoveryCause.TargetConflict;
            var latest = rejected.Current ?? (retry ? await TextFileIo.ReadAsync(fullPath, cancellationToken) : shownState);
            held = retry && latest == shownState ? rejected.Held : null;
            var feedback = ExecutorRecovery.Feedback(cause, lastError, held?.Count ?? 0);
            attempts.Add(new ExecutorAttempt(attempt, node.Model, result?.FinishReason, result?.Content ?? string.Empty, feedback));
            if (!retry) break;

            cancellationToken.ThrowIfCancellationRequested();
            consecutive = node.Id == failedNode ? consecutive + 1 : 1;
            failedNode = node.Id;
            pattern = RecoveryMemory.Pattern(job, node, cause);
            var previous = _recovery.Recall(pattern);
            var nextContext = ExecutorRecovery.ContextFor(cause, context, previous);
            var next = !escalated && held is null && cause is not (RecoveryCause.Placeholder or RecoveryCause.ContextLimit)
                ? await EscalateAsync(job, node, cause, consecutive >= 2 || previous?.Escalate == true, cancellationToken)
                : null;
            strategy = new Correction(nextContext, next is not null);
            if (next is not null)
            {
                node = next;
                escalated = true;
            }

            if (latest != shownState || nextContext != context || cause == RecoveryCause.MissingContext)
            {
                taskMessage = await BuildTaskMessageAsync(job, latest, cancellationToken, nextContext);
                shownState = latest;
                context = nextContext;
            }
            // Keep only the latest correction. Do not replay an oversized request, partial write or provider error.
            while (messages.Count > 2) messages.RemoveAt(2);
            if (result is not null && (cause != RecoveryCause.Truncated || held is not null))
            {
                messages[1] = ChatMessages.User(taskMessage);
                messages.Add(ChatMessages.Assistant(PlannerToolRunner.Limit(result.Content, 4_000)));
                messages.Add(ChatMessages.User(feedback));
            }
            else
            {
                // Some providers reject two consecutive user turns. Keep the task and guidance together.
                messages[1] = ChatMessages.User($"{taskMessage}\n\n{feedback}");
            }
        }

        var error = lastError ?? Lang.T("Executor gagal.", "Executor failed.");
        if (RecordFailure(job, node, messages, attempts, error) is { } incident)
            error += Lang.T($" Detail: menu Log → insiden {incident}.", $" Details: Log menu → incident {incident}.");
        return new ExecutorOutcome(false, null, null, error, tokens, attempts.Count);
    }
}
