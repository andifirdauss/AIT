# Planner to executor flow

Follow an AIT thread from the incoming prompt to the final result. Each section points to the relevant code. For more detail, see [How it works](07-cara-kerja.md).

<ol class="docs-flow" role="list">
  <li><strong>ThreadOrchestrator prepares the brief</strong><div>Include the code map, memory, relevant tests, and workspace and session changes.</div></li>
  <li><strong>PlannerAgent investigates and plans</strong><div>Use tools directly within the budget or delegate the investigation to the Tools Node.</div></li>
  <li><strong>PlanStream accepts settled batches</strong><div>If early execution is enabled, Executors start work on the batch. Results return to the Planner on a subsequent turn.</div></li>
  <li><strong>The Planner submits the final plan</strong><div>Merge it with earlier batches and validate dependencies. Pause the thread if a developer answer or approval is needed.</div></li>
  <li><strong>ExecutionEngine runs the remaining tasks</strong><div>Prepare the baseline before files change. Run ready tasks as dependencies and capacity permit, then collect the results.</div></li>
  <li><strong>VerificationStage checks the result</strong><div>Build, review, run unit tests, and fix issues as configured. Then continue with testing, the summary, memory, and publishing if requested and approved.</div></li>
</ol>

## 1. Preparation

`ThreadOrchestrator.ExecuteAsync` (`ThreadOrchestrator/ThreadOrchestrator.ExecuteAsync.cs:37-78`).

- A Planner node (`NodeRole.Planner`) must be active. `AiNode.FallbackNodeId` supplies the fallback chain if the model is rate-limited or unavailable. With no Planner node, AIT raises an `OrchestrationException`.
- `PlannerAgent.BuildBriefAsync` builds the brief: code map, module memory, related unit tests, endpoints found in code, test accounts, databases, `OutsideChanges` (changes made outside AIT), and `SessionChanges` (changes made in previous threads in this chat).
- AIT creates one `PlanStream` per run. `FileJournal` records writes so the thread can be rolled back.
- `WorkspaceScope` sets the project root. Writing outside it requires permission through `Approvals`.

## 2. Planner loop

`PlannerAgent.RunAsync` (`PlannerAgent/PlannerAgent.RunAsync.cs:31-145`).

On each turn, the model replies and tool calls run in parallel using `Task.WhenAll`. The tool list stays the same throughout the run to preserve the provider's prompt cache. Only a Planner that ignores the prompt to submit now gets one extra turn with `submit_plan` as its only tool.

- `PlannerToolRunner.RunAsync` runs read tools.
- Tools delegated through `AiNode.ToolDelegations` are replaced by `investigate` in the Planner's tool list. `ToolsNodeAgent` returns findings and `excerpts`, line ranges copied from source files by AIT itself.
- `run.DirectRead` lets the Planner read directly within the `DirectReadChars` budget.
- Planner turns take priority through `CliSlots.Priority()` so Executors running committed tasks do not starve the Planner.
- `ask_user` and developer approvals pause the Planner. AIT saves `PlannerConversation`; the developer's reply resumes it via `ResumeAsync` or `ResumeApprovalAsync`.
- A reply with no tool calls can be a `DirectAnswer`. AIT also tries to parse plan JSON from the reply with `ThreadPlan.TryParseFromText`.

<ol class="docs-flow" role="list">
  <li><strong>Inspect the Planner's reply</strong>
    <ul class="docs-flow-branches" role="list">
      <li><strong>No tool calls:</strong> validate any plan sent as text. If no plan or acceptable answer is present, ask for <code>submit_plan</code>.</li>
      <li><strong>Tool calls present:</strong> run the tools that can run in parallel, then inspect their results.</li>
    </ul>
  </li>
  <li><strong>If tools ran, inspect their results</strong>
    <ul class="docs-flow-branches" role="list">
      <li><strong>Question or approval:</strong> save <code>PlannerConversation</code> and pause for the developer.</li>
      <li><strong><code>commit_tasks</code>:</strong> validate and merge the batch. Send it to early execution if enabled, then keep planning.</li>
      <li><strong><code>submit_plan</code>:</strong> validate the final plan. If no plan has been accepted and there is no pause, continue to the next Planner turn within the budget.</li>
    </ul>
  </li>
</ol>

## 3. `commit_tasks`

`PlannerAgent.CommitTasksAsync`, `PlanStream` (`PlanStream.cs`).

A batch of settled tasks can be committed before the full plan is ready.

- `PlanValidator.Validate` validates the accumulated plan using `Existence` (file existence as of the batch commit) and `earlier` (IDs from previous batches). Contracts can only grow, and duplicate committed task IDs are rejected.
- Tasks on the same file get `PlanTask.After`, which waits until earlier tasks **finish regardless of outcome**. In contrast, a failed `DependsOn` skips the dependent task. An `After` task may be the one that fixes an earlier failure.
- With `AIThread:EarlyExecution` enabled (`PlanStream.ExecutesEarly`), the batch enters `ExecutionFeed` immediately. `ExecutionEngine` starts work while the Planner continues.
- The Planner reads completed results in its next turn under `# Committed task results` (`PlanStream.ResultsNote`).
- If the Planner stops for a question or fails, `DrainAsync()` finishes work already sent so files stop changing before the thread pauses or ends.

## 4. `submit_plan`

`PlannerAgent.SubmitPlanAsync` and `PlannerAgent.ValidateFinalAsync` (`PlannerAgent/PlannerAgent.ValidateFinalAsync.cs:8-25`).

1. `ThreadPlan.TryParse` parses the plan. If invalid, the Planner receives an error and revises it.
2. `submitted.RestorePaths` restores original paths from masked values.
3. Merge with `PlanStream.Committed`, then run `PlanValidator.Validate` with `Existence` and `CommittedIds`.
4. If valid, `stream.Order(merged)` adds `After` for new tasks on the same file.
5. `Approvals.UseAsync` checks permission for folders outside the project root. If permission is missing, `PlannerQuestion.ForApproval` pauses the thread with choices to allow once, always, or by pattern. The pending request stores the plan.
6. If `plan.Tasks.Count == 0`, return a direct `answer` or use `TestOnlyAsync` when the request only tests existing behavior.

## 5. Handoff to the executors

`ThreadOrchestrator.ExecuteAsync:186-207`.

- `ReportPlanAsync` displays the plan summary in the progress output.
- `stream.PrepareFinalAsync(plan, token)`:
  - Creates `ThreadTask` entries for tasks not yet sent (`Recorder.CreateTasksAsync`).
  - Runs `beforeRun` to capture the remaining unit test baseline **before** files change.
  - Prepares the final `FeedBatch` without sending it yet.
- `stream.RunAsync()` sends the final batch, closes the feed (`Complete()`), then runs and waits for `ExecutionEngine.RunAsync`.

## 6. ExecutionEngine

`ExecutionEngine.RunAsync` (`ExecutionEngine/ExecutionEngine.RunAsync.cs:10-98`).

- As a channel consumer, it can accept new batches from the Planner while early execution is running.
- A task is ready after its `DependsOn` and `After` tasks finish. A failed `DependsOn` causes `SkipAsync`; a failed `After` does not prevent execution.
- Global concurrency uses `SemaphoreSlim(MaxParallelTasks)`, with `limiter.AcquireAsync(node)` per node. `PickExecutor` selects the node.
- AIT performs `Move`, `Extract`, and `Delete` (`PlanTask.IsFileOperation`) through `FileOperations` without a model.
- For model tasks, `ExecutorAgent.ExecuteAsync` sends the system prompt, original file contents, and instructions. `EditBlockParser` parses the returned edits. One invalid block rejects the entire output. Attempts may be repeated up to `ExecutorMaxRetries`; if all fail, `RecordFailure` saves an incident with the raw output per attempt.
- Every result goes to `ExecutionFeed.Report` so the Planner can read it through `TakeFinished`, and is recorded on the `ThreadTask`.
- `ExecutionSummary` includes wall time, summed durations, and tokens.

## 7. Verification and beyond

`VerificationStage.RunAsync`:

- The build runs while the Reviewer reads the diff. Only a build failure makes the Reviewer read it again.
- Unit tests run after a successful build. `TesterAgent.TriageAsync` triages regressions; after a test fix round fails, triage moves to the Reviewer node.
- `FixTaskFactory` turns findings into `V<round>-<m>` tasks; a Reviewer finding with `"create": true` makes a file-creation task. `ExecutionEngine` runs the tasks, up to `MaxFixRounds`.
- Then come testing (`TesterAgent`), the Wrapper, `MemoryExtractor`, and optional publishing (`GitPublisher`).
