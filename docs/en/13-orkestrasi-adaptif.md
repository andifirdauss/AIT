# 13. Adaptive orchestration and performance

Since AIT 1.32.0, a change does not always need one model call per file. AIT can prepare context ahead of time, reuse current code excerpts, group small tasks, and perform some C# transformations locally. The goal is to avoid repeated work without relaxing permissions, verification, or rollback.

**Start here:** run a few normal changes, then open **Node → Benchmark → Model breakdown**. Keep slot optimization on **Observe only** while collecting a baseline. Then try **Recommend** or change one setting at a time. There is no universal speedup across projects.

## How AIT chooses a path

- Clear explanation requests use read-only investigation without commands, tests or changes. Mixed requests like “explain and then change” use regular planning.
- Small corrections to one named file, including label typos, can go straight to the planning model. For a named method, the Planner can receive a uniquely matched excerpt and check its callers. Cross-project or high-risk edits wait for the complete plan. Newly discovered batches touching SQL or a `Migrations` directory are also held. Database approvals, backups and restore rehearsals still apply.
- Within a session, AIT checks file versions, configuration, branch and masking rules before reusing excerpts. File relationships are hints about what to revisit, not proof that code is current. This working context stays in memory for up to 24 files per session and 16 sessions, expiring after 15 idle minutes.
- Ready tasks with the longest remaining chain go first, then those unlocking more distinct tasks, then plan order. Adaptive routing or Automatic slot optimization can use duration estimates from at least eight verified successful threads with comparable project, configuration, node, profile and action. Otherwise AIT uses chain length. Running tasks are not moved.

### Automatic technical choices

Add `"smartQuestions": true` to the object in `.aithread/project.json` to opt in (off by default). When the Planner can ask questions, AIT checks local evidence for helper naming, simple C# helper bodies or an existing test library. When there is no clear style convention, two matching numbered choices in different threads can be remembered under `%LOCALAPPDATA%\AIThread\smart-questions`, scoped to project, folder, extension and choice type. This never answers business questions, conflicting sources or approval requests.

### Reading timings in `/progress`

Open `/progress` after the thread finishes. Compare model response, tool, queue, active task and verification times to active time rather than elapsed time since submission. Stages can overlap; do not add their percentages. Review time only counts the remaining wait after the build. Baselines and separate retests do not contribute to percentages.

Project patterns use up to 20 comparable threads from the last 30 days. Repeated signals require at least two occurrences across at least three measured threads. Identical reads can be cache hits. Repeated builds without changes in AIT writes do not prove that external files stayed unchanged. This detail stays out of the conversation.

## One thread from start to finish

<ol class="docs-flow" role="list">
  <li><strong>Project prompt</strong><div>Local preparation looks up known outlines and references without holding up the Planner.</div></li>
  <li><strong>Planner builds the plan</strong><div>Tools Node findings and current evidence help define the contract, tasks, and dependencies. Settled batches can start early.</div></li>
  <li><strong>Scheduler runs ready tasks</strong><div>Use a local transformation when applicable. Otherwise, the Executor handles one task or a small group. Checks and journaling still apply per file.</div></li>
  <li><strong>Verify the change</strong><div>Run the configured build, review, and tests. If they fail, run a fix round within the budget.</div></li>
  <li><strong>Summary and Benchmark</strong><div>Report the outcome to the developer and record thread performance.</div></li>
</ol>

| Role | What it does |
|---|---|
| **Planner** | Investigates the request, defines the cross-file contract, and creates tasks and dependencies. Asks the developer for approval when needed. |
| **Tools Node** | Investigates with delegated tools. Returns findings and permitted excerpts, not code changes. |
| **Executor** | Applies the instructions to the assigned targets. One call can serve several targets, but status, journaling and rollback stay per file. |
| **Reviewer** | Assesses changes and suggests fixes. A joint check is not a separate verdict on every file. |
| **Tester** | Triages failing unit tests when configured and runs Auto Testing scenarios when enabled. |
| **Wrapper** | Summarizes results. For eligible small changes, AIT can produce a summary without a Wrapper call. |
| **Context Keeper** | Compacts conversation history. That is distinct from the code-excerpt cache, which checks whether files are still current. |

For a simple edit to one named local source file, AIT can select the **Direct** path: the Planner model edits without a separate planning call. C# comment and `#region` requests can group up to ten small files into one call. Documentation follow-ups can use the files actually edited by the previous finished thread in the same session. Targets stay within the project, with normal checks, journaling, and rollback. Ambiguous targets or intent, large edits, and work that needs additional tools still go through the Planner.

The Planner workflow chooses a **Fast**, **Standard**, or **Deep** path from known files and modules and reassesses it after receiving the plan. Fast uses a smaller initial overview; Deep encourages investigation by area. The path is not a manual setting and never bypasses verification. Independent tasks can run together; tasks with dependencies wait for success. When a slot opens, work on the longest known dependency chain goes first. With **Execution while planning** enabled, the Planner can hand off settled batches via `commit_tasks`.

## Inherited tools and shared context

AIT shares two things: **capabilities** and **read results**. Neither expands permissions.

1. **Capabilities are delegated per tool.** The Planner chooses a Tools Node for specific reads. That node cannot request new approval. Without `read_file`, it cannot attach file excerpts through `report_findings`.
2. **Small lookups do not always need a subagent.** `investigate` with `lookup` can run a bounded read locally if the tool is already delegated. Broader investigations use a Tools Node. **Direct Planner reads** and their budget are separate.
3. **Share only relevant context and evidence.** The Executor receives the developer request, excerpts from the session summary and recent conversation, task references, and successful dependency results. The next Planner turn can reuse `read_file` excerpts that still match current file content. Old searches and conclusions are not current evidence. Excerpts and earlier conversation do not grant additional permissions.

For example, after reading `src/OrderService.cs` lines 1–120, AIT can serve lines 40–60 from cache. A subsequent request for 100–140 may fetch only 121–140 if it can safely fill that single gap. Multiple gaps, truncated output, or changed content fall back to a normal read. AIT checks file contents on reuse, so a cache hit is not necessarily disk-free.

This is an in-memory cache, not long memory. Reuse across threads requires the same explicit session, request source, project, workspace, and masking context. File and secret-policy changes invalidate affected evidence. Credential files, out-of-project targets, and unsafe paths are not inherited. Reuse is disabled when masking is off or there are values excluded through the *not a secret* list. See [Security and privacy](12-keamanan.md) for access rules.

## Ten optimizations

### 1. Learning from history

AIT does not retrain models. It tracks first-pass outcomes, corrections, durations, tokens, and rollback signals where attribution is possible. Profiles apply to the same project and comparable executor configurations. File type estimates language and stack; instruction length and dependencies estimate complexity. See [Model selection](#model-selection) before interpreting a recommendation.

### 2. Context cache

Identical reads in flight can be shared. Complete `read_file` excerpts can satisfy a smaller range or fill one safe gap. The cache is lost on restart. Store long-lived business rules in [Memory](06-memory.md) rather than relying on this cache.

### 3. Local preparation during planning

AIT tries to prepare outlines and excerpts from a few files it already knows about. It can reuse indexed outlines whose source contents still match. Preparation is bounded and cancellable and does not edit project files, start a fresh workspace scan, or call a model.

### 4. Dynamic task size

The Planner can mark two or three small, ready, independent tasks from one plan as a group. Targets must be different and pass size and access checks. One response is split back into per-task edits. An invalid combined response falls back to ordinary calls. If only one edit fails to apply, other valid members need not be repeated. Do not group tasks that need another member's result before starting.

### 5. Deterministic transformations

For C#, AIT can sometimes skip the Executor model when adding a simple property or `using`, renaming an unambiguously bound local variable, or changing the namespace of an eligible `file` type. AIT checks the declaration and the target snapshot; ambiguous or changed targets fall back to the ordinary Executor. These transforms do not bypass journaling, permission checks, or verification. This is not a solution-wide public symbol rename.

### 6. Adaptive concurrency and queue pressure

The thread's **Max parallel** limits work in one thread. Each node's **Max parallel** limits calls across threads. Models on the same CLI engine also share its process slots. In Adaptive mode, pressure such as long queues or provider throttling can reduce new admissions; concurrency rises gradually when work succeeds without pressure. Running tasks are not cancelled. Adding node cards does not increase a shared account's quota.

### 7. Targeted failure recovery

| Symptom | What AIT may do |
|---|---|
| `SEARCH` does not match | Use the latest target and ask for a unique search excerpt. |
| The model lacks context or rejects input size | Add relevant references or compact the context, depending on the cause. |
| The edit response is truncated | Hold complete blocks in memory and request only the rest if the target is unchanged and every block can be validated together. Otherwise request the complete edit. |
| Repeated errors or token-limited output | Use a configured Executor fallback when the retry budget permits. AIT does not choose an arbitrary node. |

AIT can temporarily remember successful strategies without storing raw code. **Executor retries** handle one task; **verification fix rounds** address build, review, or test results after execution. Setting retries to `0` does not disable verification.

### 8. Impact-based verification

When the catalog and call data support it, AIT prioritizes target tests, then callers and related endpoints. Public contracts, configuration changes, and incomplete graph evidence can widen coverage. No related test does not mean the change passed. A matching `npm test` for a registered project suite can be scheduled through the built-in test stage instead of asking for shell approval for the same command. Other commands and invocations with different arguments keep their existing permission checks. An explicit **do not run tests** request skips the baseline, unit tests, and Auto Testing for that turn; it does not disable builds or reviews or change project settings. See [the unit test flow](07-cara-kerja.md#unit-tests).

### 9. Replay, simulation, and live comparison

**Replay** shows recorded timings and decisions. **Simulation** recomputes the execution schedule with the same durations and dependencies using 1–64 slots; it does not call a model. **Compare live** is separate. With consent, two non-CLI executors receive the task and a masked original snapshot. The UI sends one task; the API accepts 1–3. The result shows whether a patch applies in memory, not whether it solves the task. It does not write to the project, build it, or run code. See the [Node API reference](09-referensi-api.md#node).

### 10. Slot optimization

| **Slot optimization on this machine** | Effect |
|---|---|
| **Observe only** (default) | Collects pressure signals without changing limits. |
| **Recommend** | Shows advice without applying it. |
| **Automatic** | Requires consent. Changes the limit for future runs without exceeding the user's ceiling or **Max parallel**. |

The optimizer evaluates pressure after six recorded runs at the relevant limit. Recurring queues or throttling can lower the limit. Stable results can raise it one step, and a pass-rate drop after an automatic change can restore the previous limit. **Undo last change** is available with the policy history. This is a machine-wide policy, not a project setting. It cannot change models, permissions, or required checks.

## Model selection

The Direct path and documentation requests use the active Planner model to edit with shared context. Other tasks still use the Executor pool and routing below.

On **Node**, **Capacity** uses free slots and priority; **Recommendation** records a candidate without changing the choice; **Adaptive** uses a qualifying candidate if it is healthy and has a free slot. Insufficient evidence or an unavailable candidate falls back to capacity. Executor routing is distinct from **Slot optimization** in Benchmark.

AIT compares up to 200 initial runs from the last 30 days, with sample weight halving every 14 days. A quality recommendation needs at least eight comparable threads per model and convincing evidence: a lead of at least 15 percentage points and non-overlapping 90% Wilson intervals. Different checks are not interchangeable. Corrections or rollbacks can veto a recommendation; a joint rollback does not prove that a particular model failed. When comparable checks pass cleanly, correction frequency, duration, or tokens can distinguish candidates. Historical evidence is a guide, not a controlled experiment or a guarantee that one model is always better.

## Starting configurations by goal

These are **starting points**, not built-in presets or universal capacity targets. Set the [thread limit](02-konfigurasi.md#proxy--orchestration) under **Setting → Workflow → Execution limits**, set each node limit under **Node → Edit**, and compare similar threads after making a change.

| Goal | Start with | Look at |
|---|---|---|
| **Balanced** | Keep a stable set of nodes. Use **Capacity + Observe only** for the baseline, then try **Adaptive + Recommend** after collecting history. | Time to answer, first-pass outcomes, recorded tokens per successful task. |
| **Lower cost** | Use a capable Executor for routine edits, delegate only broader investigations, and name relevant files or symbols in the prompt. Avoid unnecessary synthetic runs or live comparisons. | Total tokens and corrections; a cheaper model can cost more if it often repeats work. |
| **Maximum speed** | Start at a stable ceiling. After simulating, try one step higher only if tasks are independent and the backend still has room. | Node and CLI queues, provider throttling, and the simulated schedule. |
| **Maximum quality** | Use a proven Planner and Reviewer for the project stack. Keep build checks, the test catalog, and relevant Auto Testing. Configure a tested fallback. | First-pass outcomes, regressions, and fix rounds, not just time. |

| Topology | Adjustment |
|---|---|
| **Single model** | You can use one model across several roles. One Executor is enough to start; duplicating a model does not add comparable evidence or provider quota. |
| **Multiple models** | Try two distinct active executors on similar work. Check inspection results and sample counts before adopting a recommendation. Use node groups to compare combinations of roles. |
| **CLI backend** | Leave room for the Planner instead of filling all process slots with executors. Increase the limit only while the CLI queue stays low. Benchmark live comparison does not accept `cli:` models. See [CLI as the model engine](03-integrasi-cli.md#official-cli-as-the-model-engine-no-9router). |

## Before and after example

Request: “Add `CustomerType` to the DTO, show it in the customer list, and update the API tests and documentation.” The contract fixes the field's name and type. UI and tests must wait for the contract and the implementation they use. Documentation that needs only the contract can start earlier.

| Part | Ordinary execution | With adaptive orchestration |
|---|---|---|
| DTO | An Executor generates a patch. | A simple C# property can be inserted locally if the declaration and snapshot match. |
| Service and API | Separate model calls. | Still separate if the service must be ready before the API. AIT does not force grouping. |
| Documentation and another small change | Each needs its own response. | They can share one call if both are ready, independent, and their targets are small. |
| Verification | Runs the project's checks. | Directly relevant tests go first; a contract change can widen the checks. |

This example shows opportunities, not a guaranteed call count. Contracts, dependencies, file size, and check results determine what happens on a real thread.

## Reading Benchmark

To compare AIT via OMP with direct OMP on the same fixture, prompt, and acceptance checks, use the [paired AIT–OMP benchmark](benchmark-ait-omp.md). Live runs are opt-in.

1. Open **Node → Benchmark**. Choose a finished thread with a plan and Planner timings. The Planner history lists up to ten recent eligible threads.
2. Open **Model breakdown**. Separate time before the Planner, model time, tool time including Tools Nodes, and queues. Metrics cover the initial answer, not manual retries or background catalog work.
3. Use **Replay & simulate** to see the phases of a task: waiting after it becomes ready, node queue, CLI process queue if applicable, model response, and application. Older history may lack those timings. Do not add parallel queue times to estimate total thread time.
4. Compare **first pass**, **fix rounds**, and **tokens per successful task** alongside duration. An inconclusive check is neither a failure nor a pass. Reused context characters are not saved tokens, and recorded tokens are not a bill.
5. For **Matched change comparisons**, use the same test project, clean Git commit, check settings, and equivalent prompt and context. Change one setting. Runs may not match if their briefs, memory, images, or checks differ.

**First task start** helps show whether preparation and planning delay execution. **Task critical path** estimates the longest dependency chain from task durations, not the whole thread. **Idle slot time** is summed across slots, so it can exceed elapsed time.

Illustrative simulation, **not a production result**: two independent tasks take 1.0 and 1.1 seconds. One slot yields an estimated 2.1 seconds of execution; two slots yield 1.1 seconds. If the second task needs the first task's result, another slot does not shorten the chain. Simulation uses recorded durations and does not predict quota, contention, different models, or end-to-end thread time. **Run synthetic test** is different: it actually calls models.

## Troubleshooting and FAQ

| Symptom | Check and act |
|---|---|
| **No workflow metrics or replay is unavailable** | Confirm the thread is eligible and finished. Older threads may have only Planner timings. Legacy replay needs enough task timings and dependencies to reconstruct the schedule. Run a small, verifiable task to produce a new recording. |
| **Long queues, short model time** | If the node queue is high, check the node limit and other threads using it. If the CLI queue is high, inspect shared process capacity rather than counting nodes. Reduce pressure before raising concurrency. |
| **Long critical path, idle slots** | Check `dependsOn`. If work must wait for a contract or an earlier file change, more slots do not help. Do not remove real dependencies. |
| **Adaptive did not select the recommended model** | Check thread logs, model health and available slots. The task profile may differ from the overall summary, or the evidence may not be comparable. Two nodes on the same model are not independent comparisons. |
| **Cache miss on a follow-up** | Stay in the same session and project. File changes, switching roots, secret policy changes, or cache expiry cause a fresh read. Do not weaken masking to gain cache hits. |
| **Many corrections or fix rounds** | Read task and test results. Clarify the target, contract, and change boundaries. If a model repeatedly produces invalid patches, check its retry budget and fallback configuration. |
| **Too few relevant tests, or coverage suddenly expands** | Check file and symbol targets in the catalog and available caller data. Contract changes or incomplete evidence can widen coverage. Unrelated green tests are not evidence that the change passed. |
| **Compare live is unavailable** | It needs two active non-CLI executors, a completed project thread with a safe snapshot, masking enabled, and consent to use quota. A patch that applies is not a substitute for build checks or tests. |

**Is this always faster or cheaper?** No. Sequential changes, expensive suites, fast-changing files, or a single-slot provider may dominate. Measure before and after on equivalent work.

**Can optimization change permissions or edit outside the plan?** It does not grant permissions. Transforms and execution still follow the plan, workspace boundaries, journaling, and [rollback](04-penggunaan.md#undoing-file-changes-rollback). Automatic optimization adjusts only the slot limit.

**When should I use Automatic?** After recommendations are consistent on real work. Set a reasonable ceiling, inspect the policy history, and return to **Recommend** or undo the change if pass rates drop.
