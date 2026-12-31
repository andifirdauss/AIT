using System.Diagnostics;
using AIThread.Common.Localization;
using AIThread.Service.CliBackend;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerAgent
{
    private async Task<PlanningResult> RunAsync(
        PlannerInput input,
        PlannerRun run,
        WorkspaceTools tools,
        ThreadRecorder recorder,
        ClientProgress progress,
        CancellationToken cancellationToken)
    {
        var messages = run.Messages;
        foreach (var lesson in recorder.Lessons) run.MemoriesRead.Add(lesson.Id);
        var node = run.Node;
        var textReplies = 0;

        // The same tool list on every step: changing it invalidates the provider's prompt cache for the whole
        // conversation. Only a planner that ignored the "submit now" message gets a submit-only extra step.
        var canPublish = !input.NoEdits && CanPublish(input, run, recorder.Thread.Prompt);
        var allTools = input.GitOnly is not null ? PlannerTools.ForGit(input.CanAsk, run.CanGit, input.Settings.CommandToolEnabled)
            : input.AnswerOnly ? PlannerTools.ForAnswer(input.CanAsk, run.CanGit, run.Groups, run.DirectRead)
            : PlannerTools.All(run.CanBuild, input.CanAsk, run.Groups, input.AutoTesting, run.CanGit, input.UnitTests is not null,
            canRunTests: input.UnitTests is { Suites.Count: > 0 }, canCommand: input.Settings.CommandToolEnabled, canPublish: canPublish, canFetch: input.Settings.WebFetchEnabled,
            databases: input.Databases is { Count: > 0 }, canChangeDatabase: input.Databases?.Any(d => d.AllowWrites) == true, directRead: run.DirectRead,
            canCommit: input.Stream is not null, earlyExecution: input.Stream?.ExecutesEarly == true);
        var permitted = input.NoEdits ? allTools.Select(t => t!["function"]!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal) : null;

        while (run.Unlimited || run.Step <= run.MaxSteps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var step = ++run.Step;
            var forcedStep = !run.Unlimited && step > run.MaxSteps;
            if (!run.Unlimited && step == run.MaxSteps)
                messages.Add(ChatMessages.User("You have reached the investigation limit. Call submit_plan now with the best plan you can make from what you already know."));
            // How the committed tasks ended since the last turn (early execution).
            if (input.Stream?.TakeFinished() is { Count: > 0 } finished)
                messages.Add(ChatMessages.User(PlanStream.ResultsNote(finished)));

            // A slot is held only while the model answers, not while tools run, so concurrent threads share the planner.
            // The conversation so far is plain OpenAI chat, so a fallback planner continues where this one stopped.
            var current = node;
            NodeReply reply;
            // The planner's turn takes the next free CLI slot ahead of its own committed tasks' executors.
            using (CliSlots.Priority())
            using (var watch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                var watching = WatchSlowStepAsync(recorder, step, current.Model, input.Settings.RequestTimeoutSeconds, watch.Token);
                try
                {
                    if (step == 1) ThreadBenchmark.Current?.BeforePlanner();
                    reply = await caller.ChatAsync(current, async candidate =>
                    {
                        if (candidate.Id != current.Id) messages[0] = await SystemMessageAsync(candidate, run.Groups, run.DirectRead, input.AutoTesting, input.UnitTests?.Settings.Authoring, input.Stream, cancellationToken);
                        return new ChatCompletionRequest
                        {
                            Model = candidate.Model,
                            Messages = messages,
                            Tools = !forcedStep ? allTools : input.NoEdits ? [PlannerTools.AnswerDefinition()]
                                : PlannerTools.SubmitOnly(input.AutoTesting, input.UnitTests is not null, canPublish, input.Stream is not null),
                            Temperature = candidate.Temperature ?? 0.2,
                            MaxTokens = candidate.MaxTokens,
                            PromptCacheKey = ChatCompletionRequest.CacheKey(recorder.Thread.Id, "planner"),
                            PlannerActivity = recorder.PlannerActivity
                        };
                    }, cancellationToken, onSwitch: s => s.ReportAsync("Planner", recorder, progress, cancellationToken));
                }
                finally
                {
                    await watch.CancelAsync();
                    await watching;
                }
            }
            node = run.Node = reply.Node;
            var result = reply.Result;
            run.Tokens += result.TotalTokens;
            run.CachedTokens += result.CachedTokens;
            run.ModelTime += reply.Elapsed;
            run.QueueTime += reply.Queued;

            if (result.ToolCalls.Count == 0)
            {
                LogStep(recorder, run, step, reply, result.ToolCalls, TimeSpan.Zero);
                messages.Add(ChatMessages.Assistant(result.Content));

                // Some models ignore tool calling and print the plan as JSON.
                if (ThreadPlan.TryParseFromText(result.Content, out var parsedPlan) && parsedPlan is not null)
                {
                    if (!canPublish) parsedPlan.Publish = null;
                    var (textPlan, errors, newFolders) = await ValidateFinalAsync(parsedPlan, input, cancellationToken);
                    if (errors.Count == 0 && newFolders.Count == 0) return Finished(textPlan, run, node);
                    // Writes outside the project need the developer's permission, which only submit_plan asks for.
                    if (errors.Count == 0) errors = ["The plan changes files outside the project root; send it through submit_plan so AIT can ask the developer."];
                    messages.Add(ChatMessages.User($"The plan is invalid:\n- {string.Join("\n- ", errors)}\nFix it and call submit_plan."));
                    continue;
                }

                if (input.NoEdits && result.FinishReason is "stop" or "end_turn" && !string.IsNullOrWhiteSpace(result.Content))
                    return Finished(new ThreadPlan { Summary = input.GitOnly is not null ? Lang.T("Hasil operasi Git.", "Git operation result.")
                        : Lang.T("Jawaban dari penyelidikan kode.", "Code investigation answer."), Answer = result.Content }, run, node);
                if (++textReplies > MaxTextNudges)
                    return DirectAnswer(result.Content, run, node, recorder, input.Stream);

                messages.Add(ChatMessages.User("Do not answer in plain text. Use the tools to investigate if needed, then call submit_plan (put the full answer in its \"answer\" field when no file change is needed)."));
                continue;
            }

            messages.Add(ChatMessages.Assistant(string.IsNullOrWhiteSpace(result.Content) ? null : result.Content, result.ToolCalls));

            // The turn's tools run in parallel, so the turn takes as long as its slowest tool (often one investigate).
            var toolClock = Stopwatch.StartNew();
            // Some providers return tool calls even when the schema was not offered. Reject before any dispatch.
            var outcomes = await Task.WhenAll(result.ToolCalls.Select(call => permitted is not null && !permitted.Contains(call.Name)
                ? Task.FromResult(new PlannerToolOutcome("Error: only the offered tools and a final answer are allowed for this request.", null, true))
                : RunToolAsync(call, input, run, canPublish, tools, recorder, progress, cancellationToken)));
            run.ToolTime += toolClock.Elapsed;
            LogStep(recorder, run, step, reply, result.ToolCalls, toolClock.Elapsed);

            ThreadPlan? accepted = null;
            (ToolCall Call, PlannerQuestion Question)? ask = null;
            for (var i = 0; i < result.ToolCalls.Count; i++)
            {
                var call = result.ToolCalls[i];
                if (outcomes[i].Question is { } question)
                {
                    // The answer becomes this call's result when the thread resumes.
                    if (ask is null)
                    {
                        ask = (call, question);
                        continue;
                    }
                    messages.Add(ChatMessages.Tool(call.Id, "Error: only one question at a time; this one was not shown to the developer."));
                    continue;
                }
                messages.Add(ChatMessages.Tool(call.Id, outcomes[i].Output));
                accepted ??= outcomes[i].AcceptedPlan;
            }

            if (accepted is not null) return Finished(accepted, run, node);
            if (ask is { } pause)
            {
                // A permission request is not a clarifying question: it does not use up ask_user.
                if (pause.Question.Approval is null) run.QuestionsAsked++;
                var conversation = new PlannerConversation(messages, node.Id, run.Step, run.Tokens, run.CachedTokens, pause.Call.Id, run.QuestionsAsked, run.CanBuild, run.ToolsNodeTokens, run.CanGit, Interlocked.Read(ref run.DirectReadChars),
                    input.Stream is { HasCommitted: true } stream ? stream.Snapshot() : null)
                {
                    Technical = pause.Question.Technical,
                    AnswerOnly = input.AnswerOnly,
                    GitOnly = input.GitOnly,
                    DeferEarly = input.Stream is { ExecutesEarly: false }
                };
                return new PlanningResult(null, run.Step, run.Tokens, run.CachedTokens, node, new PlannerPause(pause.Question, conversation), run.MemoriesRead.Count, run.ToolsNodeTokens,
                    run.ModelTime, run.ToolTime, run.QueueTime);
            }
        }

        throw new OrchestrationException(Lang.T($"Planner tidak menghasilkan rencana yang valid dalam {run.MaxSteps} langkah.", $"The planner produced no valid plan within {run.MaxSteps} steps."));
    }
}
