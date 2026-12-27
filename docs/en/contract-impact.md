# Cross-repository contract impact

Under **Projects → Detail → Business flows and change impact**, open **Cross-repository contract impact** on the project whose contract changed, such as the orders service. If a checkout app linked to the orders service in **Project integrations**, that link is also visible from the service.

1. Check up to four related projects. Only direct links confirmed on this machine are eligible. **Refresh choices** after changing links. With no selection, AIT lists changes in the source project only.
2. Choose **Working tree** to compare the current files against `HEAD`, including staged, unstaged and new files not ignored by Git. **Single commit** compares `HEAD` or a local commit ID to its first parent, not to the current working tree. An initial commit is compared to an empty tree. If local history is incomplete, obtain it separately.
3. Select **Check impact**. Search for a DTO, route, topic, project, file or test number. Deleted contracts point to lines in the old version. Renames can appear as a removal and an addition. References in other projects always use their current local checkouts, including uncommitted edits.

## Reading the evidence

- **Detected in code**: AIT found a reference with file and line. For example, a call to `GET /api/orders/42` matches `GET /api/orders/{id}`, not a `POST` to the same path. This is a possible impact, not a prediction of failure.
- **Verified by test**: AIT shows a `UT-…` number, timestamp and test line. An active test in the related project's catalog must reference the contract inside the test that ran. Its latest result and manual or post-change run history must agree and show a pass. The run must postdate the commit or the source file's last modification, and the test file and target files must still match their recorded input hash. A local file deletion without a reliable timestamp cannot receive this label. A test file, an imported summary without history, a baseline, a flaky test or a stale result is insufficient. This is evidence of a relevant local test, not proof of the two repositories being tested together or deployed. To update the evidence, run the relevant tests under **Unit tests**, then check again.
- **Not checked**: the local checkout is missing, unreadable, or the integration has a decision but no linked checkout. Restore the checkout, connect to your VPN if needed and check the link. AIT does not fetch, clone, run the application or execute tests during this analysis.
- **No match** does not mean safe. Watch for partial coverage, particularly if files or the test catalog could not be read. Dynamic calls, URLs assembled from multiple variables and some framework syntax may be missed.

Patterns include ASP.NET routes and action signatures, literal route mappings, named OpenAPI/Swagger JSON or indented YAML documents, DTO declarations (such as `OrderDto`, `OrderRequest`, `OrderResponse`), Protobuf messages, and literal topic or queue names. DTO and topic names are case-sensitive. Specification description changes may also appear. AIT skips build output, secrets, filesystem links, nested projects and files above 256 KiB. Limits per analysis: 64 changed source files, 256 contract changes, 3,000 files or 12 MiB per related project, eight references per contract per project and the latest 500 eligible test results per project.

## Local API

Loopback and same origin only. `GET /api/projects/{id}/repo-intelligence/impact` returns `{id, name}` choices. Entries without an ID represent integrations without a linked checkout, not permission to read. Candidates, team suggestions, indirect links and ordinary code analysis selections do not grant access. Planner context permission remains separate.

`POST /api/projects/{id}/repo-intelligence/impact` accepts `{"projectIds":["<related-project-id>"],"commit":"HEAD"}`. Use an empty array to check only the source. Omit `commit` or pass `null` for working tree changes; otherwise use `HEAD` or a hexadecimal Git ID of 7–64 characters. AIT rechecks links on every request. Invalid selections return 400, missing projects 404, and out-of-scope access 403.

`data.changes` lists `kind` (`api`, `dto`, `topic`), `name`, `action`, `file`, `line`. `data.repositories[].findings[].change` is a zero-based index into `changes`. Findings include `status` (`code` or `verified`), `references` and optional `test` evidence. Project status (`detected`, `noMatch`, `unavailable`) is distinct from per-contract verification. Check `partial` on both the report and each project. Responses do not contain file contents, caller URLs, test failure messages or absolute checkout paths.
