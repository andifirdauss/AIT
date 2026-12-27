# Scan center

[Indonesia](../scan-center.md) · [Project memory](06-memory.md)

Choose **Quick scan** or **Deep scan** to queue a project in AIT. Once AIT accepts the request, you can close the popup or browser. Keep AIT running. All tabs share the same queue on this AIT server. Projects run one at a time in the order received.

- **Stop** cancels a queued job. For a running job, wait for it to stop. If the scan has already finished when AIT receives the request, the result is kept.
- **Resume** adds the project to the end of the queue in the same mode. AIT reuses compatible checkpoints. An unfinished batch of files may run again. If the project path or repository identity changes while queued, AIT does not redirect the job to the new target. Check the project before starting again.
- After AIT restarts, unfinished jobs are marked stopped. **No scans restart automatically.** Resume only the projects you still want to scan. If a scan fails, check the local Git checkout, repository access and active AI nodes.
- **Completed** means the scan finished, not that its results were published. [Review the draft](06-memory.md) before publishing.

## API

All routes below support `?language=id` or `?language=en`. Responses use `{success, data, message}`. Only `POST /enqueue` requires a body.

| Method | Route | Data |
|---|---|---|
| GET | `/api/scan-center` | Latest job per project, in admission order |
| POST | `/api/scan-center/enqueue` | `{projectIds, mode}` admits the selection as one ordered batch and returns the list of jobs |
| POST | `/api/scan-center/{projectId}/quick` | Start or resume a quick scan |
| POST | `/api/scan-center/{projectId}/deep` | Start or resume a deep scan |
| POST | `/api/scan-center/{jobId}/stop` | Stop this attempt, not a later attempt |

POST returns a single job: `id`, `projectId`, `mode` (`quick` or `deep`), `state` (`queued`, `running`, `stopping`, `stopped`, `completed`, `failed`), UTC timestamps `queuedAt`, `startedAt` and `finishedAt` when known, and `message` on failure. Repeating a request while queued or running returns the active job. A different mode or a request while stopping is rejected. After the scan stops, a new request gets a new ID.

Match `projectId` with `GET /api/repo-memory` for project names, reasons scans are blocked, file progress and draft status. Direct scans under `/api/repo-memory` are not queue jobs. Local history in `%LOCALAPPDATA%\AIThread\scan-center\jobs.json` stores no project paths, code excerpts or raw errors. It is separate from scan checkpoints.
