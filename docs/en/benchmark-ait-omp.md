# Paired benchmark: AIT through OMP vs direct OMP

[Bahasa Indonesia](../benchmark-ait-omp.md)

[`scripts/benchmark-ait-omp.py`](../../scripts/benchmark-ait-omp.py) compares two headless Windows workflows on synthetic code. Each arm gets a fresh, byte-identical workspace outside the checkout. The report records the exact prompts, file hashes, allowed edits, and order.

## Offline checks

Python 3.9+; no packages needed. These commands do not invoke OMP/AIT, contact a server, or make model requests:

```powershell
python scripts/benchmark-ait-omp.py --self-test
python scripts/benchmark-ait-omp.py --pairs 2 --first direct
python scripts/benchmark-ait-omp.py --fixture equal-rule --pairs 4
```

The self-test covers correct and partial implementations, independent behavior/scope checks, model and thread classification, misrouting, listener replacement (including PID reuse), unhealthy responses, and stopping after a routing failure. Without a mode flag, output is a JSON plan (`dry_run`), not measurements.

## Start the persistent AIT lab

Use a published Windows `AIThread.exe` and SQL Server LocalDB. Use a dedicated test account or VM for filesystem isolation: the separate lab database and Redis store do not isolate all per-user AIT files or sandbox model-generated code. Do not use a production checkout, share the lab with other workloads, or enable automatic publishing or external stores.

Identify the PID of the **already-running** 9router listener on port `20128`. This read-only command lists candidate listeners; select the expected listener, not an unrelated process:

```powershell
Get-NetTCPConnection -State Listen -LocalPort 20128 | Select-Object LocalAddress, LocalPort, OwningProcess
python scripts/benchmark-ait-omp.py --start-lab 'C:\path\to\AIThread.exe' --router-pid $routerPid
```

Set `$routerPid` to the verified PID before running the launcher. The launcher refuses to start if the loopback listener identity is missing or ambiguous, its PID differs, or `GET http://127.0.0.1:20128/api/health` does not return HTTP 200 with JSON `ok: true`. The probe bypasses proxies, rejects redirects and sends no credentials. It cannot install, start, stop, or reconfigure 9router. The AIT child has `AutoStart`, `AutoInstall`, and `StopOnExit` disabled in its own environment; no production defaults are changed. The lab runs in that terminal until stopped with Ctrl+C and persists its state in LocalDB database `AITBenchmarkLab` and embedded Redis on `16379`, with data under `%LOCALAPPDATA%\AITBenchmarkLab\redis`. The HTTP port defaults to `15225`; use the same `--ait-port` for both commands if changing it. Neither port changes 9router's port.

In the **lab** UI at `http://127.0.0.1:15225`, enable orchestration and configure the active roles and fallback models. Keep the router URL at `http://localhost:20128` or `http://127.0.0.1:20128`, use built-in memory stores, and leave Business Memory on for `equal-rule`. Use 9router model IDs, not `cli:` engines. Keep the isolated AIT proxy key unset. If the existing router requires a key, configure AIT through the lab UI and supply **only the environment-variable name** to `--direct-key-env NAME`; its value goes only to the direct OMP process, never into the generated config or report. Do not disable router authentication for the benchmark. Capture the lab PID printed by the launcher as `$labPid` in the measurement terminal.

## Measure with models (opt-in)

```powershell
python scripts/benchmark-ait-omp.py --live --fixture equal-rule --pairs 4 --first ait --lab-pid $labPid --router-pid $routerPid --ait-config 'Server BUILD; roles/fallback MODEL; verification/testing SETTINGS; reasoning/context SETTINGS' > "$env:TEMP/ait-omp-report.json"
```

`--live` can consume quota or incur charges. Do not put credentials in `--ait-config`. Match AIT role models and the direct model where appropriate; otherwise this compares **two workflow configurations**, not AIT overhead alone. The default direct selector is `9router/cx/gpt-6.2-sol[1m]`; override with `--direct-model 9router/MODEL`. OMP is found on `PATH` or via `--omp`. Both arms use a temporary OMP configuration with pinned loopback URLs, no sessions, skills, extensions, project context files, or rules, and only the read/edit/write tools. Only the AIT arm registers a project, through REST; no CLI auto-bootstrap is used. Pairs run serially and alternate starting arms; use an even number for balance. The default model timeout per arm is 300 seconds (`--timeout-seconds`).

- **`simple` (default):** same tag-normalization task and prompt in both arms; only `tags.py` may change.
- **`equal-rule`:** both arms implement the same shipping policy in `shipping.py` and `checkout.py`. AIT gets a pointer to a project-scoped Business Memory page seeded via `POST /api/business/pages`, verified by reading it back; direct OMP gets that exact rule text appended to its prompt. Neither baseline file contains the rule. Both Python files compile before the trial, but the unmodified behavior fails. Seven checks cover fees, totals, the threshold, and discounts; the separate scope check rejects changes to the manifest and unrelated files. This compares two ways of supplying the same information, not the benefit of having information versus having none. `ait_wiki_seed` records the seeded page ID/version, not proof that the planner read it.

The harness records router port, PID and process start time at preflight, around each trial, and on normal benchmark completion. It checks the AIT lab identity, embedded Redis ownership, and configured router URL. Loss of health, identity changes, or routing mismatch fail the run and stop remaining trials. These are boundary checks, not continuous network tracing. The harness does not grant approvals, commit, or publish. It attempts to cancel active trial threads and remove the temporary project. If cleanup cannot be confirmed, it stops, sets `cleanup: retained`, and records the workspace; do not delete it while a thread is active.

## Interpret the report

- `passed` requires normal OMP termination with the expected provider/model, and passing `behavior` and `workspace_scope` checks. For AIT it also requires exactly one completed CLI thread on the temporary project and no pending request or task/check failures. The only scope exception is `.agents/mcp_config.json` containing the trial project's single AIT entry verified by Knowledge Hub, with nothing else in `.agents`.
- Code `0` from OMP is not sufficient. Paused, incomplete, timed-out, partially failed, misrouted and unverified trials are not successes. `preflight_error` means no trial ran; `routing_guard_failed`/`halted_for_routing` mean the report is not a valid full comparison. The harness exits `1` for those conditions, failed trials or incomplete cleanup.
- `omp_seconds` is wall time from OMP launch to exit/stop. Project registration, wiki seeding, routing checks, acceptance, and cleanup are excluded. `ait_seconds` is server timing, not directly comparable to direct OMP wall time. Summaries report status counts and medians, including `AIT − direct` only across pairs with two successes; report the number of attempted and successful pairs alongside latency.

Model fallbacks, quotas, caches, tool policy, and server load can still affect results. These small fixtures do not represent all repositories or interactive workflows. No live measurements are bundled.
