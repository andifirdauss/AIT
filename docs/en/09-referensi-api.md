# 9. API reference

Every endpoint is on the AIT host (default `http://localhost:5225`). Enums are sent as strings (`"Planner"`, `"Short"`,
`"Completed"`, …) and JSON properties use camelCase.

Messages in responses (`message`, validation errors, statuses) follow the machine's
[display language](02-konfigurasi.md#display-language); field names and enum values do not change.

## Coding CLI proxy (Claude Code, Codex, Gemini CLI, …)

| Method | Path | Details |
|---|---|---|
| `POST` | `/v1/messages` | Anthropic Messages format. Main agent requests from a session inside a project (a folder with `.git` or a build file) are orchestrated (stream or non-stream); the rest — including sessions outside a project — are forwarded to 9router. `/v1/v1/messages` is accepted too. |
| `POST` | `/v1/messages/count_tokens` | Forwarded to 9router; fallback estimate `{ "input_tokens": n }`. |
| `POST` | `/v1/chat/completions` | OpenAI Chat Completions format; the same orchestration/passthrough rules. |
| `POST` | `/v1/responses` | OpenAI Responses format (Codex CLI); the same rules. |
| `POST` | `/v1beta/models/{model}:generateContent`, `:streamGenerateContent` | Native Gemini format (the model & stream mode from the URL); the same rules. Other actions → `404`. |
| `GET` | `/v1/models` | The 9router model list; one response holds both the Anthropic and OpenAI fields. |
| `GET` | `/v1beta/models` | The 9router model list in Gemini format. |

Orchestrated replies and error messages use the format of the calling client. Auth (only checked when the *Proxy API
key* is filled in): `Authorization: Bearer <key>`, `x-api-key: <key>`, `x-goog-api-key: <key>`, or `?key=<key>`
(Gemini). Optional headers: `X-AIThread-Project` (the project root folder; `X-AIThread-Solution` with a `.sln`/`.slnx`
path from an old version is still accepted), `X-AIThread-Cwd` (working directory), `X-AIThread-Session` (session id).

An orchestrated response is one text block. The stream version uses the standard events of each format; for Anthropic:
`message_start`, `content_block_start`, `ping` (every 10 seconds while working), `content_block_delta` (`text_delta`),
`content_block_stop`, `message_delta` (`stop_reason: end_turn`), `message_stop`. Anthropic errors follow the format
`{ "type": "error", "error": { "type": "...", "message": "..." } }`.

## Claude Code hooks

Called by the HTTP hooks installed from Setting (see
[Context Keeper for /clear](03-integrasi-cli.md#context-keeper-for-clear)). Body = the Claude Code hook input (JSON); the
response is **not** wrapped in `ApiResponse`. Not redirected to HTTPS.

| Method | Path | Details |
|---|---|---|
| `POST` | `/api/hooks/claude/session-end` | Only `reason: "clear"`: records the session, then summarizes its transcript in the background. Replies with an empty `200` right away. `transcript_path` must be inside `~/.claude/projects` (or `$CLAUDE_CONFIG_DIR/projects`). |
| `POST` | `/api/hooks/claude/session-start` | Only `source: "clear"`: waits for the summary of the session `/clear`ed in the same `cwd` (at most 40 seconds), then replies `{ "hookSpecificOutput": { "hookEventName": "SessionStart", "additionalContext": "..." } }`. Without a summary: an empty `200`. |
| `POST` | `/api/hooks/claude/pre-tool-use` | The secret restorer ([Security & privacy](12-keamanan.md#restoring-the-real-values)). `{{AIT_SECRET:…}}` placeholders in `tool_input` are replaced with their real values and answered with `permissionDecision: "ask"` (or `"allow"` when `permission_mode` already accepts without asking) with `updatedInput`. An unrecognized placeholder is answered with `"deny"`. Without placeholders: an empty `200`. Only answers requests from loopback. |

## REST `/api`

Every response is wrapped:

```json
{ "success": true, "data": { }, "message": "Optional" }
```

Validation error → `400`, 9router error → `502`, not found → `404`, with `success: false` and `message`.

### CLI delegation

These endpoints are local-only and require the same origin for browser requests.

| Method | Path | Body / query |
|---|---|---|
| `GET`, `PUT` | `/api/skill/delegation` | `enabled` is required for `PUT`; defaults to `false` without a saved choice. |
| `GET` | `/api/skill/gate` | `cwd` is required. Returns `NotAProject` without a project name or root when delegation is off. |

### My Tasks

`/api/my-tasks` is local-only. Browser requests must come from the same AIT origin.

| Method | Path relative to `/api/my-tasks` | Body / query |
|---|---|---|
| `GET` | `/`, `/count`, `/overview`, `/{id}`, `/catalog`, `/classify` | List: `search`, `status`, `repositoryKey`, `projectId`, `projectSubpath`, `unclassifiedOnly`, `repositoryOnly`. Classification: `cwd`. |
| `POST` | `/`, `/upload` | JSON `message`, `classification`, `cwd`; multipart upload with `message` and `attachment-<slot>` files. |
| `PATCH` | `/{id}/status`, `/{id}/metadata` | `status`: `New`, `InProgress`, `Waiting`, `Done`; wrap each edited metadata field as `{ "value": ... }`. |
| `GET` | `/export`, `/{id}/export`, `/{id}/attachments/{attachmentId}` | ZIP or original file; `preview=true` for supported raster images only. |
| `GET`, `PUT` | `/settings` | `automatic` defaults to `false`. |
| `POST` | `/{id}/analyze`, `/{id}/work` | Analysis: optional `attachmentIds`, empty by default. `includeFollowUpNotes: true` includes saved follow-up notes; rejected if the notes are blank. Explicit thread: `projectId` required. |
| `POST` | `/{id}/work/continue` | Latest `threadId`, `message`, and optional `attachments` of `{ slot, fileName, data }` (base64). Use matching markers like `[Image #1]` or `[File #2: example.sql]`. Only after a turn ends. |

Enable automatic status per task with `PATCH /{id}/metadata` and `{ "autoStatus": { "value": true } }`. `PATCH /{id}/status` switches back to manual status.

`GET /api/threads/{id}/interaction` (local only) returns `null` or `{ token, question, options, approval }`. `POST` to the same address with `token` and either `answer` (text or a one-based option number) or `decision` (an offered permission choice). Replies apply to one pending interaction and never start a new thread.

### Setting & 9router

`streamProgressToClient` controls automatic progress. The format is fixed; older profiles containing detail and style preferences can still be imported.

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/settings` | — (also `uiLanguage` = `id`/`en`) |
| `PUT` | `/api/settings` | `nineRouterBaseUrl`, `nineRouterApiKey`, `clearNineRouterApiKey`, `proxyApiKey`, `passthroughModel`, `orchestrationEnabled`, `streamProgressToClient`, `plannerMaxSteps`, `executorMaxRetries`, `maxParallelTasks`, `requestTimeoutSeconds`, `buildEnabled` (default `true`), `buildTimeoutSeconds` (30–3600, default 300), `maxFixRounds` (0–5, default 2) |
| `PUT` | `/api/settings/language` | `{ "language": "id" \| "en" }` — this machine's display language ([Display language](02-konfigurasi.md#display-language)) |
| `POST` | `/api/settings/test-router` | `{ "baseUrl"?: "...", "apiKey"?: "..." }` — empty = use the stored values |
| `GET` | `/api/settings/claude?scope=User\|Project&projectId=` | the status of the Claude Code settings file |
| `POST` | `/api/settings/claude/apply` | `{ "scope": "Project", "projectId": "...", "proxyBaseUrl": "http://localhost:5225", "timeoutMs": null }` |
| `POST` | `/api/settings/claude/revert` | the same body as apply |
| `GET` | `/api/settings/claude/hooks?scope=User\|Project&projectId=&baseUrl=` | the status of the Context Keeper `/clear` hook in the Claude Code settings file |
| `POST` | `/api/settings/claude/hooks/apply` | installs the `/clear` hook; the same body as apply (`proxyBaseUrl` = the AIT address) |
| `POST` | `/api/settings/claude/hooks/revert` | removes AIT's `/clear` hook; other hooks stay |
| `GET` | `/api/security` | security status: `maskingEnabled`, `passthroughMasking`, `noticeAcknowledgedAt`, `masked`, `knownSecrets`, `restored`, `blockedReads` |
| `PUT` | `/api/security` | `{ "maskingEnabled": true, "passthroughMasking": true }` |
| `POST` | `/api/security/acknowledge` | the Security & privacy popup has been read (once per installation) |
| `GET` | `/api/security/secrets` | secrets detected since AIT started + the not-secret list: `items[]` (`id`, `label`, `preview`, `length`, `count`, `firstSeen`, `lastSeen`, `allowed`, `allowedAt`), `total` |
| `POST` | `/api/security/secrets/{id}/allow` | mark as not secret (the 10-character placeholder id); 404 when AIT no longer knows that id |
| `DELETE` | `/api/security/secrets/{id}/allow` | mask again |
| `GET` | `/api/security/secrets/{id}/value` | the real value (`id`, `value`); only from this computer (loopback), 404 after a restart |
| `GET` | `/api/router/status?refresh=true` | the 9router status (without `refresh` the last monitor result is used) |
| `GET` | `/api/router/models?refresh=true` | 9router models & combos (60-second cache) + models of the installed official CLIs (`cli:claude:…`, `cli:codex`, `cli:gemini:…`, `cli:agy:…`) |
| `GET` | `/api/router/cli?refresh=true` | official CLIs usable as a model engine: Claude Code, Codex, Gemini, Antigravity (installed, path, version) |

### Prompt Inspector

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/prompt-inspector/{nodeId}` | Optional `revision`. Returns the saved configuration preview, prompt sections, token estimates, warnings, and revisions. |
| `POST` | `/api/prompt-inspector/{nodeId}/revisions` | `{ label, instructions }`. Up to 32 revisions per node. |
| `PUT` | `/api/prompt-inspector/{nodeId}/active` | `{ revisionId }`: revision ID, `null` for the node default, or the zero UUID for built-ins without extra instructions. |
| `DELETE` | `/api/prompt-inspector/{nodeId}/revisions/{revisionId}` | The active revision cannot be deleted. |
| `POST` | `/api/prompt-inspector/{nodeId}/compare` | `{ revisionA, revisionB, cases: [{ input, expected }], consent: true }`. 1–3 synthetic cases; unavailable for CLI-backed models. |
| `GET`, `PUT`, `DELETE` | `/api/prompt-trace/{nodeId}` | Capture status and records (same loopback origin only). `PUT`: `{ enabled }`. `DELETE`: clear and disable. Secret masking must be enabled to capture. |

### AIT Knowledge Hub

Loopback only. Web writes require `X-AIT-Hub-UI: 1`. See [permissions and reports](05-menu.md#ait-knowledge-hub).

| Method | Absolute path | Result / body |
|---|---|---|
| GET | `/api/hub/settings` | `{enabled, options, legacyEnabled}`. `legacyEnabled` indicates existing permissions still in effect when global settings have not been saved. |
| PUT | `/api/hub/settings` | `{enabled, options, preserveClients?}`. Knowledge Hub settings; use `preserveClients: true` to save context settings without changing the selected clients. Disabling Knowledge Hub does not revoke Database Hub access. |
| GET | `/api/hub/clients` | App cards `{id, name, fullCliId, knowledge, database}`. `fullCliId: null` means Full AIT proxy is unavailable. |
| PUT | `/api/hub/clients/{client}` | `{mode: "knowledge" or "database", enabled}`. Updates one grant without changing the other grant or the proxy. |

`options`: `cursor`, `claude`, `codex`, `antigravity`, `files`, `notifications`, `autoRefresh` (booleans); `cliKnowledge` (CLI IDs with Knowledge Hub access); `desktopBudgetTokens` (256–12,000) and `fileBudgetChars` (1,024–120,000) (integers). The file bridge is opt-in.

Relative paths below use the `/api/hub/{projectId}` prefix. Per-project `PUT` and `DELETE` are no longer supported.

| Method | Relative path | Result / body |
|---|---|---|
| GET | `/` | Project status, including `warnings`, `changes`, `reports`, `lastActivityAt`, `lastActivity`. |
| POST | `/preview`, `/test` | Pass `options` directly as the body. Preview changes or test connections for this project without saving permissions. |
| GET | `/context?query=` | Project context text to copy. |
| POST | `/prepare` | Prepare project context again. |
| GET | `/summary`, `/timeline?take=100` | Session summary and project activity, latest first. |
| GET | `/diagnostics?client=cursor` | Statistics from the last 500 successful desktop requests; client filter optional. |
| GET | `/api/hub/inbox` (absolute) | Queue across enabled projects. Use each report’s project ID for review. |
| POST | `/reports` | `{module, summary, files?, keywords?, tests?, business?, commit?, changeId?}`. Initial status `Pending`. |
| POST | `/reports/{id}/approve` or `/reports/{id}/reject` | Human review. Result `Approved` or `Rejected`. |
| GET, POST | `/identity?source=…`, `/tool/{name}?source=…` | `source` is a connector ID from `/api/hub/clients`. Requires `X-AIT-Desktop: 1` and no Origin. Identity returns `{projectName, knowledge, database}`. Each call rechecks access. No approvals, arbitrary SQL, or writes. |

SSE `hub.notice`: `projectId`, `projectName`, `kind` (`prompt`, `context`, `files`, `commit`, `report`, `warning`), `text`. No prompt content.

### Setup

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/setup/status?refresh=true` | the setup steps from the current state: `steps[]` (`id` = `system`/`router`/`nodes`/`project`/`cli`/`memory`, `title`, `required`, `done`, `detail`), `requiredCount`, `requiredDone`, `isComplete`. `refresh` = check 9router now (otherwise the last monitor result is used) |
| `POST` | `/api/setup/router` | `{ "baseUrl": "...", "apiKey"?: "..." }` → `status` (the shape of `/api/router/status`), `saved`, `message`. Tested first; only saved when 9router is online and the key is accepted. An empty `apiKey` = use the stored key |
| `POST` | `/api/setup/preset` | `{ "strongModel": "...", "cheapModel"?: "...", "toolsNode": true, "reviewer": false, "tester": false, "contextKeeper": true }` → `nodes[]` (`node`, `created`). Creates/updates the `AIT …` nodes (see [Setup](05-menu.md#setup)); an empty `cheapModel` = the strong model |
| `GET` | `/api/setup/profile` | the team setup profile file `aithread-setup` v1 (a JSON download, enums as names, empty fields not written) |
| `POST` | `/api/setup/profile/import` | `{ "profile": { … }, "sections"?: ["Router", "Orchestration", "Nodes", "Memory", "Business", "Skills"], "nodeMode": "Merge"\|"Replace", "secrets"?: { "nineRouterApiKey", "shortPassword", "longPassword", "businessPassword" }, "copyExistingMemory": true, "dryRun": true }` → `dryRun`, `sections` (the ones in the file), `changes[]` (`section`, `text`), `secrets[]` (`id`, `label`, `stored`), `warnings[]`, `errors[]`. Empty `sections` = all; `dryRun` defaults to `true` |

### CLI

The backend of the **CLI** menu. `{id}` = `claude-code`, `oh-my-pi-provider`, `codex`, `gemini-cli`, `opencode` or
`qwen-code`; another id → `404`. `scope` = `Global` or `Project` (only `claude-code` and `gemini-cli` have `Project`; for
the others `projectFile` in the CLI list is `null`, `/projects` returns an empty list, and the `Project` scope → `400`).

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/cli` | the CLI list (`id`, `name`, `description`, `globalPath`, `projectFile`, `note`) and the default `proxyBaseUrl` |
| `GET` | `/api/cli/{id}/status?scope=&projectId=&proxyBaseUrl=` | the file status: `path`, `fileExists`, `enabled`, `currentBaseUrl`, `preview` |
| `GET` | `/api/cli/{id}/projects?proxyBaseUrl=` | the `enabled`/`currentBaseUrl`/`path`/`error` status of each registered project |
| `PUT` | `/api/cli/{id}/toggle` | `{ "scope": "Project", "projectId": "...", "enabled": true, "proxyBaseUrl"?: "..." }` — `enabled: false` removes the provider configuration. `Global` activation for `oh-my-pi-provider` and `opencode` is local only and installs the adapter after saving the provider. `enabled` refers to the provider; `adapter` has `ready`, `state`, `variant`, `message`, also available on local GET status while enabled. `ready: false` does not roll back the provider. |

### Node

| Method | Path | Body |
|---|---|---|
| `GET` | `/api/nodes` | Effective `isActive` and `priority`. With a group active, `manualIsActive` and `manualPriority` hold the manual values for editing. |
| `GET` | `/api/nodes/groups` | `id`, `name`, `notes`, `isActive`, `members[]` (`nodeId`, `priority`), ordered `skills[]` |
| `POST` | `/api/nodes/groups` | Unique `name` (1–100 characters), optional `notes` (up to 1,000), `members` (at least one), `skillIds` (ordered list, may be empty). Creates without activating. |
| `PUT` | `/api/nodes/groups/{id}` | Same body as POST. An active group must remain complete. |
| `PUT` | `/api/nodes/groups/active` | `{ "groupId": "…" }` or `{ "groupId": null }` for manual mode. Checks Planner, Executor, Wrapper and the 10 distinct skills per member limit. |
| `DELETE` | `/api/nodes/groups/{id}` | Inactive groups only. Keeps nodes and skills. |
| `GET` | `/api/nodes/executor-routing` | `projectId?` — per-kind evidence and recommendations |
| `PUT` | `/api/nodes/executor-routing` | `{ "mode": "Capacity" }` — `Capacity`, `Recommendation`, `Adaptive` (global) |
| `GET` | `/api/nodes/health` | Per observed model ID: `status` (`unknown`, `healthy`, `degraded`, `login`, `cooldown`, `ready`, `checking`), `reason`, `consecutiveFailures`, `lastSuccess`, `lastFailure`, `retryAt`. No model calls |
| `POST` | `/api/nodes/background/{task}/test` | `wiki` or `skill`: directly test the saved background model or automatic Planner. Same result as a node test; can use tokens |
| `GET` | `/api/nodes/pipeline` | — (`isReady`, counts per role, `issues`) |
| `GET` | `/api/nodes/benchmark/planner-threads` | Up to 10 threads with Planner timings; `measurement` includes initial outcomes, brief time, index reads and `usage[]` by role/model, `null` for older history |
| `GET` | `/api/nodes/benchmark/replay/{threadId}?slots=2` | Replay and simulate 1–64 slots without a model |
| `POST` | `/api/nodes/benchmark/compare-live` | `threadId`, `firstNodeId`, `secondNodeId`, `consent: true`, `maxTasks` 1–3 (default 1). Uses quota on two non-CLI executors |
| `GET`, `PUT` | `/api/nodes/benchmark/optimizer` | Inspect or set `mode` (`observe`, `recommend`, `auto`) and `ceiling`; `auto` requires `confirm: true` |
| `POST` | `/api/nodes/benchmark/optimizer/undo` | Restore the policy before the last change |
| `GET` | `/api/nodes/benchmark/changes` | `samples`, `unmatched`, `comparisons[]` by work type and matched case. `configurations[]`: first-pass, checked and unchecked counts, total fix rounds, average initial answer time, total `usage[]` and `threadIds[]`. No model calls |
| `GET` | `/api/nodes/{id}` | — |
| `POST` | `/api/nodes` | `name`, `role` (`Planner`, `ToolsNode`, `Executor`, `Reviewer`, `Tester`, `Wrapper`, `ContextKeeper`), `model`, `temperature`, `maxTokens`, `maxConcurrency`, `priority`, `systemPrompt`, `isActive`, `skillIds` (optional, order = the order in the prompt, at most 10; not sent/`null` = the node's skills are not changed), `fallbackNodeId` (optional; a node with the same role, `null` = no fallback; 400 when the role differs, it is the node itself, or the chain loops), `toolDelegations` (optional, Planner only: `[{ tool, toolsNodeId }]`, `tool` one of `list_directory`, `find_files`, `search_text`, `find_symbol`, `find_references`, `read_file`, `search_memory`, `read_memory`, `read_thread`, `run_build`; `toolsNodeId` a node with the `ToolsNode` role; not sent/`null` = delegations are not changed; 400 when a tool is unknown/duplicated or the target is not a Tools Node), `autoTesting` (optional, Planner only: `true`/`false`; not sent/`null` = not changed; other roles are always `false`). The node response holds `toolDelegations: [{ tool, toolsNodeId, toolsNodeName, toolsNodeActive }]` and `autoTesting` |
| `PUT` | `/api/nodes/{id}` | the same as POST |
| `DELETE` | `/api/nodes/{id}` | — |
| `POST` | `/api/nodes/{id}/test` | — (`success`, `reply`, `latencyMs`, `tokens`, `error`) |
| `PUT` | `/api/nodes/{id}/fallback` | `fallbackNodeId` (optional, `null` = drop): make that node the fallback of **every** node with the same role in one transaction; the chosen node itself is not changed. The reply's `data` is how many nodes changed; 400 when the role differs, `fallbackNodeId` is the node itself, or a chain would loop (nothing is stored) |

### Project

| Method | Path | Body |
|---|---|---|
| `GET` | `/api/projects` | — (each project: `name`, `rootPath`, `stacks[]`, `exists`, thread/session/memory counts, `key`, `keySource` = `File`/`Manual`/`GitRemote`/`Local`, `manualKey`) |
| `GET` | `/api/projects/{id}` | — (`project`, `modules[]` = the solution/build files inside the project, `sessions[]`) |
| `GET` | `/api/projects/{id}/approvals` | — → the project's *always* permissions on this machine: `id`, `kind`, `target`, `createdBy`, `createdAt`, `lastUsedAt`, `useCount` |
| `POST` | `/api/projects/{id}/approvals` | `{ "kind": "Command", "target": "npm install *" }` → the permission list; adds an exact command or a pattern (ending in ` *`). A pattern that is too broad/risky → `400` |
| `DELETE` | `/api/projects/{id}/approvals/{grantId}` | — revokes the permission; AIT asks again before that action |
| `POST` | `/api/projects` | `{ "path": "D:\\Source\\MyApp" }` (a folder; a path inside a project registers that project, a file path uses its folder). `400` for a drive, Home, or a system folder |
| `POST` | `/api/projects/batch` | `{ "paths": ["D:\\Source\\A", "D:\\Source\\B"] }` → `registered`, `alreadyRegistered`, `errors` |
| `GET` | `/api/projects/browse?path=` | without `path` = the drive list. Result: `path`, `parent`, `folders[]` (`name`, `path`, `isProject`, `stacks[]`), `projects[]` (project roots in that folder: `name`, `path`, `stacks[]`, `isRegistered`, `projectId`), `quickLocations[]` |
| `GET` | `/api/projects/scan?path=&depth=4` | `depth` 1–8. Result: `root`, `projects[]` (the same shape as `browse`), `foldersScanned`, `truncated`, `elapsedMs` |
| `PUT` | `/api/projects/{id}/key` | `{ "key": "eep" }` — a manual key (empty/`null` = remove); `.aithread/project.json` still wins. Memory under the old local key moves along (so do its module list & code map) |
| `POST` | `/api/projects/{id}/git/refresh` | — → the number of threads whose state changed. Asks git again for the change state of every followed thread of the project (last 30 days); each change is sent over SSE `thread.git` |
| `GET` | `/api/projects/{id}/git` | — → `isRepository`, `hasRemote`, `fetchMinutes` (as set; `null` = the default), `effectiveFetchMinutes`, `lastFetchAt`, `lastFetchError`, `followedThreads` |
| `PUT` | `/api/projects/{id}/git` | `{ "fetchMinutes": 15 \| 0 \| null }` — the automatic `git fetch` interval (0–1440 minutes, 0 = off, `null` = the default 15) → same shape as `GET` |
| `POST` | `/api/projects/{id}/git/fetch` | — → `git fetch --all --prune` now, then the followed threads are checked again; same shape as `GET` (failure = `lastFetchError`) |
| `GET` | `/api/projects/{id}/environments` | — → `id`, `name`, `ref`, `order`, `isProduction`, `refFound` + `refCommit` (the ref in this clone), `changes` (changes that reached it), `lastSeenAt` |
| `PUT` | `/api/projects/{id}/environments` | `{ "environments": [{ "name": "dev", "ref": "origin/develop", "isProduction": false }, …] }` — the whole list (order = display order, at most 20; names of letters/digits/`_`/`.`/`-`, not `work`). Shared per project key; a changed ref or a removed environment forgets what was seen in it → same shape as `GET` |
| `POST` | `/api/projects/{id}/environments/refresh` | — → looks for the changes that reached each environment now; same shape as `GET` |
| `GET` | `/api/projects/{id}/git/ingest` | — → `enabled`, `ref`, `effectiveRef` (the ref read in this clone; `null` = none), `since`, `maxPerRun`, `done`, `skipped`, `failed`, `lastIngestedAt`, `recent[]` (`id`, `commit`, `status` = `Pending`/`Done`/`Skipped`/`Failed`, `title`, `author`, `committedAt`, `claimedBy`, `memoryId`, `note` (e.g. `copy of <id>`, `squash of N commit(s)`), `createdAt`, `branch` (the working branch the commit came from; `null` = from the ref)), `workingBranch` (the branch checked out is read too), `currentBranch` (that branch in this clone; `null` = detached `HEAD`), `outside` (while off: the commits made outside AIT in the last `outsideDays` days that AIT does not know, at most 200; `null` when on), `outsideDays`. `404` when the project does not exist or has no key |
| `PUT` | `/api/projects/{id}/git/ingest` | `{ "enabled": true, "ref": "origin/develop" \| null, "since": null, "maxPerRun": 10, "workingBranch": true }` — shared per project key; `since` `null` = unchanged (turning it on again = from now); `workingBranch` `null`/absent = unchanged → same shape as `GET` |
| `POST` | `/api/projects/{id}/git/ingest/run` | — → one pass now: `ingested`, `skipped`, `failed`, `problem` (why it did not run) |
| `GET` | `/api/projects/{id}/codemap?search=&module=` | the code map: `path`, `module`, `layer` (`UI`/`Entry`/`Logic`/`Data`/`Infra`/`Test`), `area`, `source` (`Heuristic`/`AI`/`Manual`), `updatedAt` (at most 500 rows) |
| `PUT` | `/api/projects/{id}/codemap` | `{ "path": "src/Bl/UserBL.cs" \| "UserBL", "module": "Account", "layer": "Logic" \| null }` — a manual correction, never overwritten; a class/file name is looked up in the project files (400 when it does not exist or matches more than one) |
| `POST` | `/api/projects/{id}/codemap/scan` | maps the source files not mapped yet (at most 3,000) → `files`, `mapped`, `modules` |
| `GET` | `/api/projects/{id}/structure?rescan=false` | Code structure: `folders`, `files`, `parsedFiles`, `thirdPartyFiles`, `types`, `members`, `languages[]` (`language`, `files`, `types`), `scanMs`, `reparsed`, `scannedAt`, `truncated`, `functionsWithCalls`. Scans when the last result is older than 1 minute or `rescan=true` |
| `GET` | `/api/projects/{id}/structure/folder?path=` | the content of one folder (empty `path` = the root): `folders[]` (`name`, `path`, `files`, `types`, `thirdParty`), `files[]` (`name`, `path`, `language`, `types`, `members`, `thirdParty`, `parsed`), `hiddenFiles` (more than 1,000 files) |
| `GET` | `/api/projects/{id}/structure/file?path=` | `types[]` (`name`, `kind`, `namespace`, `container`, `line`, `isPartial`, `members[]`) and `functions[]`; a member: `name`, `kind` (`method`/`constructor`/`property`/`event`/`function`), `line`, `endLine`, `signature`, `key` (methods/functions with a body; for `/structure/calls`), `calls` (the number of calls already read by the Tools Node; `null` = never read) |
| `GET` | `/api/projects/{id}/structure/calls?key=` | the calls of one function: `path`, `symbol`, `startLine`, `endLine`, `status` (`Done`/`Failed`), `error`, `model`, `scannedAt`, `changed` (the function body differs since it was read), `calls[]` (`kind` = `Function`/`Method`/`Http`/`View`/`Sql`/`Other`, `target`, `line`, `resolvedPath`, `resolvedSymbol`, `resolvedLine`). `404` when it was never read |
| `GET` | `/api/projects/{id}/structure/groups` | the Class view: `key`, `name`, `isFolder` (files without a namespace are grouped per folder; `key` starts with `/`), `types` |
| `GET` | `/api/projects/{id}/structure/types?group=` | `name`, `container`, `kind`, `files`, `members`, `isPartial` |
| `GET` | `/api/projects/{id}/structure/class?group=&name=&container=` | a class merged from all its declarations: `files[]` (`path`, `line`), `members[]` (+ `path` when the class is spread over several files) |
| `GET` | `/api/projects/{id}/structure/search?q=` | at least 2 characters; at most 100: `kind` (`type`/`member`/`file`), `name`, `detail`, `path`, `line` |
| `DELETE` | `/api/projects/{id}?includeSharedMemory=false` | threads are kept; memory on this machine is deleted, memory in a shared store only when `includeSharedMemory=true`; when another clone with the same key is still registered, the memory moves to that clone. The unit test catalog follows the memory |

### Activity and deployment

- `GET /api/projects/{id}/team`: `shared` and `active[]` with thread, developer, branch, targets and expiry.
- `GET /api/projects/{id}/deployments`: environments with refCommit, lastConfirmed and the last ten events.
- `POST /api/projects/{id}/deployments`: [CI/CD report and token](07-cara-kerja.md#deployment-reports). Identical retry: `duplicate: true`. 503 disabled, 401 unauthorized, 400 invalid, 404 unknown project/environment, 409 different content or ref.

### Unit tests

A project's [unit test](07-cara-kerja.md#unit-tests) catalog, shared through the project key (`400` when the project has
no key yet). Responses **never** hold the snapshot of a test file's content; only `hasSnapshot`.

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/projects/{id}/unit-tests` | — → `projectKey`, `settings` (`mode` = `Relevant`/`All`/`Off`, `authoring` = `OnRequest`/`AutoLogic`/`Off`, `keepSnapshots`, `timeoutSeconds`, `updatedBy`, `updatedAt`), `suites[]` (`framework`, `stack`, `manifest`, `perTestResults`, `problem`), `testerAvailable`, `tests[]`: `id`, `number`, `displayNumber` (`UT-0012`), `title`, `purpose`, `scenario`, `module`, `layers[]`, `keywords[]`, `targetFiles[]`, `framework`, `testProject`, `testFile`, `className`, `methodName`, `selector`, `requires[]`, `state` (`Active`/`Quarantined`/`Obsolete`/`Removed`), `origin` (`Ait`/`Scanned`/`Regenerated`), `createdBy`, `createdThreadId`, `createdAt`, `obsoleteReason`, `obsoleteThreadId`, `obsoleteBy`, `obsoleteAt`, `quarantineReason`, `lastResult` (`Unknown`/`Passed`/`Failed`/`Error`/`Skipped`/`NotFound`), `lastRunAt`, `lastRunBy`, `lastDurationMs`, `lastMessage`, `lastSkipReason`, `hasSnapshot` |
| `PUT` | `/api/projects/{id}/unit-tests/settings` | `{ "mode": "Relevant", "authoring": "OnRequest", "keepSnapshots": true, "timeoutSeconds": null }` — `timeoutSeconds` 10–3600 or `null` (follows *Build timeout*). `keepSnapshots: false` deletes the existing snapshots |
| `POST` | `/api/projects/{id}/unit-tests/scan` | — → `found`, `added`, `updated`, `moved`, `missing` (active tests no longer found in the code), `labeled`, `warnings[]`. Labels tests with a cheap model |
| `POST` | `/api/projects/{id}/unit-tests/run` | `{ "ids": ["..."], "all": false }` (`all` = every active test; `ids` may hold quarantined/obsolete tests) → `ran`, `passed`, `failed`, `skipped`, `durationMs`, `tests[]` (`id`, `displayNumber`, `title`, `result`, `durationMs`, `message`, `skipReason`), `warnings[]`. The results and the snapshots of passing tests are recorded in the catalog |
| `GET` | `/api/projects/{id}/unit-tests/{testId}/history` | the run history (at most 20): `phase` (`baseline`/`after`/`manual`/`flaky`), `result`, `durationMs`, `message`, `skipReason`, `machine`, `runBy`, `threadId`, `runAt` |
| `POST` | `/api/projects/{id}/unit-tests/{testId}/reactivate` | — → the test. An obsolete or quarantined test is active again; `400` for other statuses |
| `GET` | `/api/projects/{id}/test-accounts` | — → `projectKey`, `canSave`, `problem` (the reason when there is no project key), `accounts[]` (`id`, `username`, `role`, `attributes` a string object, `notes`, `createdBy`, `updatedBy`, `createdAt`, `updatedAt`), `settings` (the `devPassword` in use, `devPasswordIsDefault`, `devPasswordSource` = `default`/`developer`/`chat`, `impersonation`, `sideEffectsAcknowledgedBy`, `sideEffectsAcknowledgedAt`, `updatedBy`, `updatedAt`), `attributeKeys[]` |
| `POST` | `/api/projects/{id}/test-accounts` | `{ "username": "atasan01", "role": "Manager", "attributes": { "Unit": "Sales" }, "notes": null }` → the account. A username is unique per project (case-insensitive), without spaces; at most 30 attributes, 200 accounts |
| `PUT` | `/api/projects/{id}/test-accounts/{accountId}` | the same as `POST` → the account |
| `DELETE` | `/api/projects/{id}/test-accounts/{accountId}` | — → `true` |
| `GET` | `/api/databases` | — → local connection catalog. Passwords are not returned; `hasPassword` reports whether one is stored |
| `POST` | `/api/databases` | `{ "name": "orders-dev", "provider": "SqlServer", "host": "localhost", "port": 1433, "database": "Orders", "username": "reader", "password": "…", "options": null, "environment": "Dev", "maxRows": 50, "allowWrites": false, "description": null }` → connection. Names are unique in the catalog |
| `PUT` | `/api/databases/{databaseId}` | like POST; password `null` = keep, `""` = clear → connection |
| `DELETE` | `/api/databases/{databaseId}` | — → `true`; the connection must not be selected by any project. Its backups are deleted |
| `POST` | `/api/databases/test` | `{ "id": null, "database": { … } }` → test result; if `id` is set and password is `null`, use the stored password |
| `GET` | `/api/projects/{id}/databases` | — → `catalog` (id, name, engine, environment, write access), `selected` (selected IDs) |
| `PUT` | `/api/projects/{id}/databases/{databaseId}` | — → select a connection for the project |
| `DELETE` | `/api/projects/{id}/databases/{databaseId}` | — → unlink a connection; backups are retained |
| `GET` | `/api/projects/{id}/databases/backups` | — → backups (`id`, `databaseName`, `environment`, `table`, `statement`, `rows`, `bytes`, `threadId`, `createdAt`, `executedAt`, `affectedRows`, `restoredAt`, `restoredBy`, `fileExists`) |
| `POST` | `/api/projects/{id}/databases/backups/{backupId}/restore` | — → `success`, `updated`, `inserted`, `deleted`, `message`; 409 when the restore failed (nothing committed) |
| `PUT` | `/api/projects/{id}/testing-settings` | `{ "devPassword": "123" }` — empty/`null` = back to the default `Test@1234` → `settings` |
| `PUT` | `/api/projects/{id}/testing-settings/impersonation` | `{ "status": "available", "how": "GET /Account/LoginAs?username={{target}}", "back": null, "roles": ["Administrator"], "confirmed": true }` — `status` `available`/`none`/`unknown`; `available` requires `how` and `roles` → `settings` |
| `POST` | `/api/projects/{id}/testing-settings/impersonation/detect` | — → `settings`. A code scan + a cheap model; the result is not confirmed (`impersonation.source` = `scan`) |
| `GET` | `/api/projects/{id}/test-scenarios` | — → scenarios[]: `id`, `slug`, `title`, `description`, `version`, `level`, `baseUrl`, `steps[]` (`order`, `role`, `action`, `target`, `instruction`, `values` an object field → value, `expect`), `roles[]` (`role`, `username`), `fields[]`, `sourceThreadId`, `sourceFollowUp`, `missing[]`, `lastOutcome`, `lastRunAt`, `lastRunBy`, `createdBy`, `updatedBy`, `createdAt`, `updatedAt` |
| `POST` | `/api/threads/{id}/follow-ups/{number}/scenario` | — → the scenario. Creates a scenario from a follow-up test suggestion (the same one again when it was made before) |
| `GET` | `/api/projects/{id}/test-scenarios/{scenarioId}/excel` | — → an `.xlsx` file (`<slug>.xlsx`) to fill in; sheet names in the display language |
| `POST` | `/api/projects/{id}/test-scenarios/import` | multipart `file` (.xlsx, at most 5 MB; sheets in either language) → `scenario`, `accountsAdded[]`, `warnings[]`. 400 with the list of wrong rows |
| `POST` | `/api/projects/{id}/test-scenarios/{scenarioId}/run` | `{ "acknowledge": true }` → the origin thread id (progress through SSE on that thread). 400 when a role has no account yet, there is no origin thread, or the side effects are not confirmed yet (`acknowledge` false) |
| `DELETE` | `/api/projects/{id}/test-scenarios/{scenarioId}` | — → `true` |
| `POST` | `/api/projects/{id}/unit-tests/{testId}/confirm-removal` | `{ "removeCode": true }` → `test`, `threadId`. Obsolete tests only: the status becomes `Removed`, the snapshot is deleted, and when `removeCode` is set and its test file exists, a Dashboard thread starts to remove that test's code (`threadId`) |

### Memory

- `GET /api/memory/smart?projectId=…&text=…`: evidence, potential duplicates or conflicts and selection reasons. `POST /api/memory/smart/{id}` with `{projectId, version, action}` (`confirm` or `retire`) for the reviewed version.
- `GET /api/memory/long/{id}/history` with `projectId` or `knowledge=true`, optional `before`. `POST /api/memory/long/{id}/history/{revisionId}/restore` with the same scope and `expectedHash` from history. On `409`, reload before deciding.

`GET /api/memory?kind=Lesson` lists regression lessons. Manual `POST` and `PUT` cannot create or edit a `Lesson`; `DELETE` remains available.

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/memory` | `level`, `type`, `projectId`, `search`, `module`, `layer`, `kind`, `labeled` (`true`/`false`), `needsReview`, `environment` (with `projectId`: only memory whose change reached that environment), `page`, `pageSize` (at most 200). Each memory holds `gitAuthor`, `gitBranch`, `gitCommit` (origin) and `gitState` (the state of its change in the author's clone, from `ThreadChanges`), `fromCommit` (summarized from a commit made outside AIT) |
| `GET` | `/api/memory/stats` | `unlabeledCount`, `reviewCount`, `shortOffline`, `longOffline` (using an offline local copy), `syncConflicts` (total conflicts) |
| `GET` | `/api/memory/{level}/{id}` | — |
| `POST` | `/api/memory` | `{ "type": "Project", "projectId": "...", "module": "User", "extraModules": ["Invoice"], "kind": "Rule", "keywords": ["Description", "Deskripsi"], "layers": ["Logic"], "area": null, "description": "..." }` → a short memory. `module`, `kind`, at least one keyword (at most 16) and `description` are required; `extraModules` is optional (at most 3); knowledge only `Pitfall`/`Pattern`/`Architecture`. The module is matched to the module list (name/alias/plural) or added; everything is normalized to PascalCase (capitalized abbreviations in module names are kept: `MKPP`, `KlaimDF`). A memory response holds `extraModules[]`; the `module` filter of `GET /api/memory` matches the other modules too |
| `PUT` | `/api/memory/{level}/{id}` | the same as POST; an unlabeled memory becomes labeled (its old label is kept in `legacyLabel`) |
| `DELETE` | `/api/memory/{level}/{id}` | — |
| `POST` | `/api/memory/{id}/promote` | — (short → long) |
| `POST` | `/api/memory/consolidate` | — (the number moved) |
| `GET` | `/api/memory/export` | `level`, `type`, `projectId`, `search`, `includeUnitTests` (default `true`) → an `aithread-memory` JSON file; the unit test catalog in `unitTests[]` (with snapshots), left out when `search` is filled in or `type=Knowledge` (see [Memory](06-memory.md#export--import)) |
| `POST` | `/api/memory/import` | body = an export file (v1–v4); query `mode` (`Skip` default / `Overwrite`; does not apply to unit tests), `dryRun` (`true` = summary only). The result also holds `unitTestsAdded`, `unitTestsUpdated`, `unitTestsRenumbered`, `unitTestsSkipped` |
| `GET` | `/api/memory/modules?projectId=&knowledge=false` | the module list: `name`, `aliases[]`, `description`, `memories`, `files` (`knowledge=true` = the knowledge memory modules) |
| `PUT` | `/api/memory/modules/{name}?projectId=&knowledge=` | `{ "name": "KlaimDF", "description": "...", "aliases": ["Pengguna"] }`; every field is optional. `name` renames the module (it may change only upper/lower case): memories, the code map and the wiki follow; a name used by another module is refused |
| `POST` | `/api/memory/modules/merge?knowledge=` | `{ "projectId": "...", "from": "Pengguna", "into": "User" }` → the merge history |
| `POST` | `/api/memory/modules/check?projectId=&knowledge=` | checks for duplicate modules now → the number of merges + suggestions |
| `GET` | `/api/memory/merges?projectId=&knowledge=` | the history: `from`, `into`, `status` (`Applied`/`Undone`/`Suggested`/`Rejected`), `reason`, `confidence`, `decidedBy`, the counts of `memories`/`files`/`pages` |
| `POST` | `/api/memory/merges/{id}/undo` \| `accept` \| `reject` | undoes an applied merge; accepts or rejects a suggestion |
| `GET` | `/api/memory/review?projectId=` | `memories[]` (needing review), `merges[]` (suggestions), `duplicates[]` (`first`, `second`, `similarity`) |
| `GET` | `/api/memory/relabel` | the label migration status: `running`, `phase`, `pending`, `labeled`, `needsReview`, `lastRunAt`, `lastMessage`, `backupPath`, `detail` (what that phase is working on, e.g. `KN2018_KCO (1/5) · 12/40 files named in memory`) |
| `POST` | `/api/memory/relabel` | runs the label migration now (in the background) |
| `GET` | `/api/memory/changelog` | the status of migrating old memory to module summaries: `running`, `pendingFacts`, `pendingModules`, `shortFacts` (still in short memory), `summaries`, `done`/`total`/`module` (the running pass), `lastRunAt`, `lastMessage`, `backupPath`, `aiAvailable`, `totalFacts`/`migratedFacts` (the overall progress, kept after a restart) |
| `GET` | `/api/settings/memory-storage` | `shortMemory`, `longMemory`, `businessMemory` with status per store: `connected` (original server), `description`, `localReplica`, `syncConflicts`. Passwords are never returned. |
| `PUT` | `/api/settings/memory-storage` | `{ "shortMemory": {…}, "longMemory": {…}, "businessMemory": {…}, "copyExistingData": true }` — `businessMemory` may be left out (the store does not change). Result: `settings`, `copiedShort`, `copiedLong`, `copiedBusiness`, `warnings[]` |
| `POST` | `/api/settings/memory-storage/test` | `{ "level": "Short"\|"Long"\|"Business", "store": {…} }` |

A memory item carries `projectKey`; `projectId`/`projectName` point to the project on this machine (another clone of the
same project when the memory was written by another developer). Structured labels: `label` (the display `Module · Layer ·
Kind`, or the old label when unlabeled), `module`, `layers[]`, `kind`, `area`, `keywords[]`, `labeled`, `legacyLabel`,
`reviewReason`.

### Project integrations

All writes below require `X-AIT-Discovery: 1`. Reports include `preferences`, `analyzing`, `analysisError` and `links[].advice` when available. `unresolvedHttp` lists request locations whose HTTP destination could not be traced; these findings do not appear in `links`.

- `POST /api/discovery/{id}/settings`: `{ enabled, onChange, useTeam, confirm }`. Enabling requires `confirm: true` and queues analysis.
- `POST /api/discovery/{id}/analyze`: `{}` or `{ sourceId, name, note }` (up to 1,000 characters). Read the report again until `analyzing` is false.
- `GET /api/discovery/{id}/evidence?sourceId=…&name=…&fingerprint=…&index=…`: sanitized evidence line, zero-based index. Does not accept arbitrary paths.
- `POST /api/discovery/{id}/confirm`: `{ selections: [{ sourceId, name, targetId, fingerprint }], confirm: true }`. Only high-confidence links qualify. For a single recommendation, include its `fingerprint` and `confirm: true` with the action; `reject` dismisses a suggestion without linking.

Loopback only. `GET /api/discovery` returns project IDs awaiting review. `GET /api/discovery/{id}` returns the graph, evidence, candidates and local permissions. `POST /api/discovery/{id}` requires `X-AIT-Discovery: 1` and `{action, sourceId, name}`. Actions: `scan`, `later`, `workspace`, `forget`, `search`, `link`, `unlink`, `remote`, `clone`, `unavailable`, `external`, `ignore`. Supply `path`, `targetId` or `remote` as appropriate. Search, workspace approval, clone, link and unlink require `confirm: true`. `shareContext` and `shareTeam` are independent, defaulting to false. On `unlink`, `shareTeam: true` removes team metadata too. The `later` action suppresses the automatic reminder list until the next local day; project reports remain available.

### Cross-repository analysis

Loopback only. `GET /api/projects/{id}/repo-intelligence/projects` lists available projects. Send `POST /api/projects/{id}/repo-intelligence` with `{ "projectIds": ["…"] }`, including the current project and up to four others, without duplicates. Check `coverage` and `limited` before interpreting `sites`, `edges`, `flows` or `candidates`. Indices refer to `sites` in that response.

### Repository baseline

`POST /api/repo-memory/{projectId}/deep-scan` starts or resumes a deep scan. Check `GET /api/repo-memory` for `isDeepScanning`, `deepScanEligible`, `deepScanCompleted`, `deepScanReused`, `deepScanPublished`. Completed files alone do not indicate that both stores were updated.

| Method | Path | Description |
|---|---|---|
| `GET` | `/api/repo-memory` | Local repository status: `projectId`, `projectName`, `currentCommit`, `scannedCommit`, `isStale`, `isScanning`, `scannedAt`, `blockedReason` |
| `POST` | `/api/repo-memory/{projectId}/scan` | Scan the local commit into a draft. Both modes return `hasDraft` and `pendingCount` |
| `GET` | `/api/repo-memory/{projectId}/draft` | Version, commit, staleness, comparison and findings per module; `null` if no draft |
| `POST` | `/api/repo-memory/{projectId}/draft/review` | `{version, ids, action, text?}`: `approve`, `reject`, or `edit` one finding (up to 800 characters). Use the new version from the response |
| `POST` | `/api/repo-memory/{projectId}/draft/publish` | `{version}`; publish once all decisions are made, or close without writing if all findings were rejected |
| `POST` | `/api/repo-memory/{projectId}/offer` | Claim a CLI offer (or blocked reason) at most once per eight hours, or `null` |

All endpoints take optional `language=id` or `language=en`.

### Business memory (business wiki)

- `GET /api/business/projects/{projectId}/rules?search=&uncovered=true&includeArchived=true&skip=0` — optional filters, 50 rules per page.
- `GET /api/business/projects/{projectId}/rules/{pageId}/{ruleId}` — references, tests, candidates, versions and history.

See [Business memory](06-memory.md#business-memory-business-wiki). `projectId` is always the id of the project on this
machine; pages are stored per project key.

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/business/projects/{projectId}` | — (`projectKey`, `keyIsShared`, `pages[]` without content, `pendingThreads`, `lastDigestAt`, `digestRunning`, `storeDescription`) |
| `GET` | `/api/business/pages/{id}` | — (`page`, the Markdown `content`, a ready-to-show `html`) |
| `POST` | `/api/business/pages` | `{ "projectId": "...", "module": "TO", "title": "Transfer Order", "summary": "...", "labels": "to, transfer order", "content": "# …", "autoUpdate": true, "changeNote": "…" }` |
| `PUT` | `/api/business/pages/{id}` | the same body + `version` (the version being edited). The page was changed by someone else → `409` |
| `DELETE` | `/api/business/pages/{id}` | — ; with its revisions and the images no other page uses |
| `GET` | `/api/business/pages/{id}/revisions` | — (`version`, `title`, `changeNote`, `author`, `editKind` = `Ai`/`Manual`/`Restore`, `sourceThreadIds[]`) |
| `GET` | `/api/business/pages/{id}/revisions/{version}` | — (+ `content`) |
| `POST` | `/api/business/pages/{id}/revisions/{version}/restore` | — ; becomes a new version |
| `POST` | `/api/business/preview` | `{ "content": "# …" }` → HTML (the same as a stored page) |
| `POST` | `/api/business/assets` | `{ "projectId": "...", "pageId": null, "data": "data:image/png;base64,…", "caption": "Form TO" }` — PNG/JPEG/GIF/WebP at most 5 MB (checked from the file content); the same image is stored once per project. Result: `id`, `url` |
| `GET` | `/api/business/assets/{id}` | the image file (permanent cache) |
| `POST` | `/api/business/digest?projectId=` | summarizes the waiting threads now → `threads`, `pagesCreated`, `pagesUpdated`, `images`, `warnings[]`. `400` when another summary is running |
| `GET` | `/api/business/settings` | — (`enabled`, `intervalHours`, `model`, `developerName`, `effectiveDeveloperName`) |
| `PUT` | `/api/business/settings` | `{ "enabled": true, "intervalHours": 6, "model": null, "developerName": "Andi" }` |
| `GET` | `/api/business/projects/{projectId}/environments/{environment}` | — → `environment`, `pages[]` (`pageId`, `module`, `title`, `slug`, `summary`, `version` = the revision that holds, `workingVersion` = the working wiki's version now, `updatedAt`), `missing` (working pages not in the environment yet) |
| `GET` | `/api/business/pages/{id}/environments/{environment}` | — → the page as above + `content`, `html`. `404` when the page is not in that environment yet |
| `GET` | `/api/business/projects/{projectId}/compare?left=&right=` | `left`/`right` = an environment name or `work` (the working wiki) → `pages[]` (`pageId`, `module`, `title`, `status` = `same`/`changed`/`left`/`right`, `leftVersion`, `rightVersion`, `diff[]` (`kind` = `same`/`add`/`del`/`skip`, `text`; `skip` = how many unchanged lines are folded)), `changes[]` (`threadId`, `title`, `author`, `branch`, `side` = `left`/`right`, `commit`) |

### Thread & dashboard

`GET /api/threads/{id}` includes `inputTokens`, `outputTokens`, and `cachedInputTokens` when measured. Input already includes cached tokens. `null` means unavailable.

CLI progress (loopback only):
- `GET /api/threads/{id}/progress`: status, stage timings, tasks, fix rounds, results and latest activity. Thread details also include this object as `progress`. Missing times are `null`.
- `GET /api/threads/{id}/progress?history=true&language=en`: include `performance` for a finished thread. Use `language=id` for Indonesian. Ordinary requests and SSE omit performance history.
- `GET /api/threads/{id}/progress/stream`: SSE `progress` frames contain the object directly, starting with the current snapshot. A `ping` is not work activity. Reconnect to get a fresh snapshot.
- `GET /api/progress/requests/{requestId}`: full thread ID for the adapter request UUID (`metadata.aithread_progress` or the `X-AIThread-Progress` header). Returns `null` before binding or after expiry. The identifier is not forwarded to the model.

`TeamOverlap`: `Once`, `Deny`, `WaitForTeam`, `Independent` (`allowIndependent`), `SeparateBranch` (`separateBranch`). No persistent grant.

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/threads` | `take` (default 30, at most 200), `projectId`, `search` (a whole or starting thread ID, prompt text, or project name), `sessionId` (only the threads of that chat session) |
| `GET` | `/api/threads/sessions` | `projectId`, `take` (default 20, at most 100) → the project's `aithread chat` sessions, most recent first: `sessionId`, `title` (the first prompt), `lastPrompt`, `turns`, `startedAt`, `lastAt`, `lastStatus` |
| `GET` | `/api/threads/{id}` | — (the summary, `planJson`, the final response, metrics including `reviewerModel`/`reviewerTokens`/`verificationMs`, tasks, `verificationJson`: `outcome` `passed`/`failed`/`unverified`, `command`, `reviewerModel`, `rounds[]` holding `build` (`status`, `headline`, `errors[]`, …), `review` (`approved`, `summary`, `issues[]`, `error`), `unitTests` (the unit test summary of the round, the same shape as `unitTestJson.rounds[]`), `fixTasks[]`, `unfixable[]`; `unitTestMs` and `unitTestJson`: `outcome` `passed`/`failed`/`skipped`, `mode`, `testOnly`, `suites[]`, `problems[]`, `restored[]` (`number`, `file`, `how` = `moved`/`snapshot`/`method`/`task`/`regenerate`/`missing`, `note`), `notes[]`, `baselineRan`, `baselineCached`, `baselineMs`, `rounds[]` (`round`, `ran`, `passed`, `failed`, `skipped`, `durationMs`, `commands[]`, `regressions[]`, `preexisting[]`, `triage`, `testerModel`, `fixTargets[]`), `tests[]` (`id`, `number`, `title`, `file`, `decision`, `baseline`, `baselineCached`, `after`, `verdict` = `ok`/`fixed`/`regression`/`preexisting`/`new-failing`/`failing`/`flaky`/`skipped`/`notfound`/`missing`/`obsolete`, `message`, `skipReason`, `triage`, `triageReason`, `durationMs`), `testerModel`, `summary`; `testerModel`/`testerTokens` (including unit test triage)/`testingMs`, and `testingJson`: `outcome` `passed`/`failed`/`blocked`/`skipped`, `level`, `baseUrl`, `browser`, `testerModel`, `summary`, `error`, `steps`, `scenarios[]` (`title`, `status`, `details`), `requests[]` (`method`, `url`, `requestBody`, `status`, `reason`, `contentType`, `location`, `responseBody`, `durationMs`, `error`; the login password masked as `{{password}}`), `browserErrors[]`, `loginUser`, `loginNeeded`/`loginUrl` (the tester stopped to ask for a login), `askedLogin` (the question was sent to the chat)) |
| `POST` | `/api/threads` | `{ "projectId": "...", "prompt": "...", "images"?: [{ "mediaType": "image/png", "data": "<base64 without a data: prefix>" }], "sessionId"?: "chat:<32 hex>" }` → the thread id, runs in the background (*Dashboard* source). `sessionId` is optional (used by `aithread chat`): the planner gets the earlier turns of that session (the latest context pack + the turns after it), the context keeper updates its summary after the thread, and a planner question waiting in that session is answered by this prompt (the same thread goes on); 400 when it is not `chat:` + 32 hex digits. `images` is optional (used by `aithread chat`), in the order of `[Image #N]` in the prompt: at most 6, at most 6 MB each, png/jpeg/gif/webp checked from the content and matching `mediaType`; 400 when a rule is broken or the base64 is invalid. Body limit 50 MB. |
| `GET` | `/api/threads/{id}/source-preview?path=…&start=…&end=…` | Local only. Numbered UTF-8 excerpt from the current file in the thread’s project (`end` is optional). At most 512 KiB per file and 2,000 lines per range. In the thread details, click a reference such as `src/app.js:28-35` or `src/app.js:28,35,66` to jump to a line. |
| `GET` | `/api/threads/{id}/artifacts`, `/api/threads/{id}/artifacts/{versionId}` | Local only. `{ versions: [{ versionId, filePath, savedAt, bytes }], incomplete }` or the original file download for that version. |
| `POST` | `/api/threads/{id}/source-preview/open` | `{ "path": "src/app.js", "editor": "vscode", "line": 28 }` → opens the original file in VS Code at the selected line. For Notepad, use `editor: "notepad"` or omit `editor`; the line is not used. Local only, limited to files in the thread’s project. |
| `POST` | `/api/threads/{id}/cancel` | — |
| `POST` | `/api/threads/{id}/retry` | — → the thread id. Runs the plan tasks that did not succeed again in the background (without the planner). 400 when the thread is running, was rolled back, or there is nothing to retry. |
| `POST` | `/api/threads/{id}/test` | `{ "username"?: "...", "password"?: "..." }` (optional; a login for this testing, not stored) → the thread id. Runs Auto Testing again from the stored testing plan in the background (the code is not changed). 400 when only one of username/password is filled in, the thread is running, is not *Completed*, was rolled back, has no UI/API testing plan, or there is no active Tester node. |
| `POST` | `/api/threads/{id}/follow-ups/{number}/run` | — → the thread id. Runs one follow-up test suggested by the Tester (the `followUps` part of `testingJson`) in the background: the scenarios of that suggestion, the project's test accounts, the remembered values (`values`). Its result is in `followUps[].lastRun`; new suggestions from that run are added. 400 for the same reasons as `/test`, or when the suggestion number does not exist. |
| `GET` | `/api/threads/{id}/rollback` | — → a preview `{ canRollback, reason, files[]: { filePath, action, problem } }`; `action` = `restore` / `delete` / `unchanged` / `conflict`. Changes nothing. |
| `POST` | `/api/threads/{id}/rollback` | — → `{ restored, deleted, files[] }`. All or nothing: 400 without touching any file when there is a `conflict`. |
| `POST` | `/api/threads/{id}/git/refresh` | — → the `git` part of the thread detail (see below) after asking git again |
| `GET` | `/api/threads/{id}/approval` | — → the permission the thread waits for `{ items[]: { kind, target, detail, pattern }, reason, allowAlways, text, afterThread, allowPattern, allowAll }` or `null`; `kind` = `WriteOutside`/`Command`/`Host`/`Commit`/`Push` |
| `POST` | `/api/threads/{id}/approval` | `{ "decision": "Once" \| "Always" \| "Deny" \| "AlwaysPattern" \| "AlwaysAll" }` → the thread id (`AlwaysAll` = every command of the project, grant `*`); the planner continues in the background, or the commit/push runs and its result is added to the thread's response. `400` when the thread waits for no permission. |
| `GET` | `/api/dashboard/summary` | — |
| `GET` | `/api/dashboard/logs` | `take` (default 200), `minLevel` (`Debug`/`Info`/`Success`/`Warning`/`Error`), `threadId` |
| `GET` | `/api/health` | — |

The thread detail (`GET /api/threads/{id}`) also holds `git` (`null` outside a git repository): `branch`, `baseCommit`,
`author` (the origin when the thread started), `state`, `commits[]`, `checkedAt`, `files[]` (`filePath`, `state`, `commit`, `edited`).
The thread summary (`GET /api/threads`) holds `gitState`. See [Git state of a thread's change](07-cara-kerja.md#git-state-of-a-threads-change).

### Log & diagnostics

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/diagnostics/incidents` | `threadId`, `q` (search title/category/message/stack trace), `take` (default 200) → `[{ id, createdAt, lastAt, count, level, category, title, threadId, projectId, exceptionType, fileCount }]`, newest first |
| `GET` | `/api/diagnostics/incidents/{id}` | — → `{ …, categories[], message, stackTrace, files[]: { name, size } }` |
| `GET` | `/api/diagnostics/incidents/{id}/files/{name}` | `download` (bool) → the companion file's text |
| `DELETE` | `/api/diagnostics/incidents/{id}` | — → number deleted |
| `DELETE` | `/api/diagnostics/incidents` | — → deletes every incident |
| `GET` | `/api/diagnostics/logs` | — → `[{ name, size, modifiedAt, current }]` log files in `%LOCALAPPDATA%\AIThread\logs` |
| `GET` | `/api/diagnostics/logs/{name}` | `tail` (50–5000, default 500), `q` (line filter) → `{ name, lines[], truncated }` (masked) |
| `GET` | `/api/diagnostics/export` | `days` (1–90, default 3), `incidents`, `activity`, `runLogs` (bool, default `true`), `threadId` → ZIP file (secrets masked) |

### System

Used by `scripts/aithread.ps1` for the background instance.

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/system` | — (`processId`, `startedAt`, `environment`, `contentRoot`) |
| `POST` | `/api/system/shutdown` | — ; requires the `X-AIThread-Shutdown` header and only from localhost, otherwise `403`. Shuts AIT down cleanly: running threads are cancelled and recorded first. |

### Telegram

The Telegram card on the Setting page — see [Prompts from Telegram](11-telegram.md).

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/telegram` | — (`enabled`, `hasBotToken`, `botTokenMasked`, `state` = `Disabled`/`Starting`/`Running`/`Error`, `botUsername`, `error`, `lastPollAt`, `chats[]`) |
| `PUT` | `/api/telegram` | `{ "enabled": true, "botToken": "123456789:AAE…", "clearBotToken": false }` — an empty `botToken` = keep the stored token. A new token is verified with Telegram (`getMe`); rejected → `400`. |
| `POST` | `/api/telegram/chats/{id}/allow` | — ; allows the chat, the bot sends a confirmation to that chat |
| `DELETE` | `/api/telegram/chats/{id}` | — ; deletes the chat. An allowed chat has its access revoked and is told. |

`chats[]`: `id`, `chatId`, `displayName`, `username`, `isAllowed`, `activeProjectId`, `activeProjectName`, `createdAt`,
`lastMessageAt`; chats waiting for permission come first. The token is never returned (only `botTokenMasked`).

### Skill

The Skill menu and the skill suggestions in the Node modal — see
[Skills on a node](07-cara-kerja.md#skills-on-a-node).

| Method | Path | Body / query |
|---|---|---|
| `GET` | `/api/skills/settings` | — (`model`, `maxPromptChars`, `storeDirectory`) |
| `PUT` | `/api/skills/settings` | `{ "model": "cc/claude-opus-4", "maxPromptChars": 40000 }` — `model` `null` = the model of the active Planner node |
| `GET` | `/api/skills/sources` | — (`id`, `url`, `name`, `kind` = `GitHub`/`GitLab`/`Git`/`RawFile`/`Web`, `ref`, `subPath`, `status` = `Queued`/`Fetching`/`Analyzing`/`Ready`/`Failed`, `error`, `skillCount`, `lastPulledAt`) |
| `POST` | `/api/skills/sources` | `{ "url": "https://github.com/anthropics/skills" }` — an invalid or existing link → `400`; the fetch runs in the background |
| `POST` | `/api/skills/sources/{id}/sync` | — ; fetches again (`400` while it is still being processed) |
| `DELETE` | `/api/skills/sources/{id}` | — ; deletes the source, its skills (and their node and group attachments), and its folder |
| `GET` | `/api/skills?query=` | the skill list (`id`, `sourceId`, `sourceName`, `name`, `description`, `tags`, `relativeDir`, `nodeCount`, `groupCount`, `snippet`); `query` searches the name, description, tags, source and skill content — matches in the name/description come first, ones that only match in the content carry a `snippet` (text around the keyword) |
| `GET` | `/api/skills/{id}` | the detail + `content`, `folder`, `entryFile`, `files[]`, `nodeNames[]`, `groupNames[]` |
| `POST` | `/api/skills/suggest` | `{ "prompt": "I need you to be a reliable engineer", "role": "Executor" }` → at most 6 suggestions (`id`, `name`, `description`, `sourceName`, `reason`, `score` 0–1, `recommended`). An empty store → `400`; 9router failed → `502`. |

`GET /api/nodes` and `GET /api/nodes/{id}` include personal `skills[]` followed by additional `groupSkills[]` without duplicates (`id`, `name`, `description`, `sourceName`), plus `fallbackNodeId` and `fallbackNodeName`. When saving a node, send only personal `skillIds`. Invalid groups return `400`; unknown group IDs return `404`.

## SSE `/api/stream`

```
GET /api/stream?types=log,router,thread     # filter by event type prefix
GET /api/stream?threadId={id}               # every event of one thread
```

Every event is named after its type, with the data `{ "data": …, "threadId": "…", "timestamp": "…" }`. A `ping` event is
sent every 15 seconds when it is quiet.

| Event | `data` |
|---|---|
| `log` | a log entry: `level`, `category`, `message`, `threadId`, `projectId`, `createdAt` |
| `router.status` | the 9router status (sent every monitor interval; also when the connection opens without `threadId`) |
| `thread.created` | `id`, `projectId`, `status` |
| `thread.updated` | `id`, `status`, `planSummary`, `totalMs`, `error` |
| `thread.progress` | Short activity: `stageStartedAt`, `at`, `text`, `detail`, `urgent` |
| `thread.git` | `threadId`, `projectId`, `state` (`Uncommitted`/`Staged`/`Committed`/`Pushed`/`ModifiedOutside`/`Stashed`/`OnOtherBranch`/`Discarded`/`Lost`), `commits[]` — the git state of a thread's change changed |
| `approval.requested` | `threadId`, `projectId` — the thread waits for developer permission (`GET /api/threads/{id}/approval`) |
| `approval.changed` | `projectId` — an *always* permission was added or revoked; or `threadId`, `projectId`, `nextThreadId` — a permission request of the thread was answered (`nextThreadId` = the thread that goes on: usually the thread itself, both after a commit/push and when the paused planner resumes; a new thread only when the planner could not be resumed) |
| `thread.output` | Planner or Tester activity: `{ "kind": "planner.tool", "tool": "read_file", "detail": "…" }` or `kind: "tester.tool"` |
| `task.updated` | the full task object (status, node, duration, diff, error, …) |
| `task.output` | a piece of executor model output: `taskId`, `taskKey`, `text` |
| `memory.changed` | `id`, `action` (`created`, `updated`, `deleted`, `promoted`, `consolidated`, `imported`, `relabel`, `summary`, `changelog`, `merged`, `unmerged`, `suggested`, `rejected`) |
| `project.changed` | `id`, `action` |
| `node.changed` | `id`, `action` |
| `node.health` | `model`, `health` (same status shape as `/api/nodes/health`) |
| `telegram.changed` | `action` (`status`, `created`, `allowed`, `deleted`, `project`); the chat `id` for chat changes, `status` for bot status changes |
| `skill.changed` | `sourceId`, `status` (the source status), `action` (`added`, `deleted`) when present, `error` when it failed |
| `incident.recorded` | `id` — a new incident in the Log menu (the event's `threadId` is set when it belongs to a thread) |
| `business.changed` | `action` (`created`, `updated`, `deleted`, `running`, `finished`, `settings`), the page `id` and/or `projectKey` |
| `sidebar.activity` | Menu areas with work in progress, sent when the connection opens and when active areas change. Not sent on single-thread streams. |
| `sidebar.work` | Snapshot of running work and work that ended less than 60 seconds ago: `id`, `areas`, `operation`, `startedAt`, `endedAt` (UTC, `null` while running). Sent when a matching global stream opens and when work starts or ends; `[]` when empty. An end time does not indicate success. |
| `sidebar.log` | A brief signal with no log contents, used by the sidebar activity indicator. |
| `ping` | — |

Example in the browser:

```js
const source = new EventSource('/api/stream?types=task,thread');
source.addEventListener('task.updated', e => console.log(JSON.parse(e.data).data));
```
