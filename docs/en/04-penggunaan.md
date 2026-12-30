# 4. Everyday usage

## Workflow

1. Make sure 9router and AIT are running (the *9router* pill in the AIT sidebar is green).
2. Open your CLI (Claude Code, Codex, Gemini CLI, …) in a project folder that is pointed to AIT.
3. Type your request as usual.
4. Follow the progress in the CLI, or open Dashboard → the thread for the details.
5. Review the changes with `git diff`.
6. Run the follow-up steps the summary mentions yourself (build, SQL/migration scripts, restart).
7. Continue with the next prompt — the earlier conversation and memory are read by the planner too.

## Reading the output in the CLI

AIT uses one format. The project and thread appear once. The interactive panel appears after 2 seconds so quick answers do not flash a panel. After 5 seconds it adds one detail line if there is activity to show. After 30 seconds without new work, that line shows the age of the last activity. A ping is not evidence of work. Permission requests and fallback switches appear immediately.

Example during verification:

```text
AIT · SampleApp · 5e469b54

✓  Planner       2 tasks · 12s
✓  Execution     2/2 succeeded · 5s
   T1  ────────        Index.cshtml
   T2     ───────────  UserService.cs
⠋  Verification  Fixing 2 findings · 18s
   Round 1 · 1 fix task
```

The timeline begins when the first task starts. A line shows when a task ran, not a completion percentage. Tasks may start before the planner finishes. Total time does not double-count overlapping work. Issues being fixed are summarized. The final answer calls out failed or skipped checks, outstanding issues and any action needed.

The panel clears when the work ends. Type `/progress` to see stages, durations, timeline, fix rounds and status for the AIT thread in this session. This does not rerun work or call a model. Close it with `Esc`. Older threads only show recorded data.

Use [terminal chat or an interactive adapter](03-integrasi-cli.md). Text-only clients receive static summaries without animation. **Setting → Proxy & orchestration → Show progress in the CLI** hides automatic progress without removing the identity or final answer. Old style and detail preferences no longer apply. More technical details are on the thread page.

## Writing effective prompts

AIT is most effective for changes that touch several files/layers at once.

- **Name the layers you want**: "the field in the UI, JS, the API parameter, the service parameter & validation, DDL".
- **Point to an existing example** so the planner copies its pattern: "the same as the `Email` column in the same form".
- **State the limits**: "do not change the public API", "use an EF migration, not an SQL script", "at most 500
  characters".
- **One feature per prompt.** Large changes are more accurate when split into several prompts in sequence.
- **Questions can be asked directly** ("where is the user validation?"). The planner reads the code and answers without
  creating tasks — no executor runs.
- **Uncommitted changes can be referred to directly** ("review my changes", "continue what I was working on", "what
  changed since yesterday's commit?"). In a git repository, the planner reads `git status`, `git diff` and the commit
  history itself through the [git tools](07-cara-kerja.md#3-planner), so the diff does not have to be pasted.

## What AIT does not do

- It does not run migrations, checkout/merge/rebase/reset, or package installs (`npm install`, `composer install`, a
  manual restore) on its own. Besides the project's **build** (when *Automatic build & verification* is on) and the
  **unit tests** of the [project catalog](07-cara-kerja.md#unit-tests) (`dotnet test`, jest/vitest/mocha, pytest,
  PHPUnit, Maven/Gradle, `go test`, `cargo test`), the planner has a `run_command` tool for **read-only** commands
  (e.g. `curl` GET to see the shape of an API response, git reads, tool versions), `web_fetch` to read web pages, docs or
  APIs over GET, and `start_process` for a dev server that must keep running while it investigates. Commands that may change something,
  `curl` to an outside host, **commit/push**, and changes to files **outside the project folder** only run after you
  allow them, see [Developer permission](#developer-permission). Other steps are named in the summary.
- It runs your application only for testing. With [Auto Testing](02-konfigurasi.md#auto-testing-tester-node), AIT tries
  the application on localhost (browser and HTTP requests); one that is not running yet is started and then stopped
  again after testing ([Running the application](07-cara-kerja.md#running-the-application)). AIT does not fix code based
  on the testing results.
- It does not use the CLI's built-in tools: while orchestration is on, the CLI works as a conversation view. For work
  that needs to run commands other than the build, turn *Orchestration on* off for a while (the CLI becomes a plain agent
  through 9router) or revert the integration.
- It does not ask permission per edit inside the project — executors write straight to the files. Work in a git repo.

## Reviewing the result

- `git diff` / `git status` to see every change.
- Dashboard → click the thread → click a task row to see its instruction, summary, **diff**, error and model output
  (live output is only visible when the page is already open while the task runs).
- A failed task: read the reason on the `❌` line or in the task detail. Failed because of the provider/model (503, rate
  limit): reply `retry` (see [Retrying failed tasks](#retrying-failed-tasks)). Failed because of its content: try again
  with a more specific prompt for that part only, e.g. "continue the description validation in UserService that failed
  earlier".

Thread status:

| Status | Meaning |
|---|---|
| Completed | The planner answered directly, or at least one task succeeded (other failed tasks, build errors/reviewer findings left after verification, and failed testing scenarios are recorded in the error column). |
| Failed | No task succeeded, or the planner/9router failed. The cause shows in the CLI and in the thread detail. |
| Cancelled | Stopped by you. |
| Changes undone | The file changes of this thread were reverted with **Undo file changes** (see below). |

## Cancelling

- Stop the request in the CLI while the thread runs (e.g. **Esc** in Claude Code) — the request is cut and the thread is
  cancelled.
- Or open the thread detail → **Cancel thread**.

Unfinished tasks are stopped and write nothing. Tasks that **already** finished before the cancel stay in the files. To
revert them, use **Undo file changes** (below).

## Retrying failed tasks

Thread detail → **🔁 Retry failed** (shown when the thread is completed, failed or cancelled and still has plan tasks
that did not succeed), or straight from the CLI chat: reply **`retry`** (also `retry failed tasks`, `try again`,
`ulangi`, `ulangi yang gagal`, `coba lagi`). An answer that still has failed tasks writes this hint under *Needs
attention*.

- From the chat, what is retried is the last AIT thread in that chat (and the same project), with progress and the
  answer shown in the chat like a regular thread. In `aithread chat`, press **Ctrl+C** twice to cancel. Only that short reply on its own is recognized —
  "retry the validation in UserService" stays a regular prompt. When the last thread has no task that can be retried
  (a planner that failed before making a plan, or every task already succeeded), `retry` is also run as a regular
  prompt: the planner reads it together with the earlier conversation.

- After an interruption, send `continue remaining` in the same session. `retry backup` uses a configured fallback Executor without changing routing. `stop keep` cancels remaining tasks without discarding results. To undo changes, review the **Rollback** preview on the thread page. AIT never resumes tasks automatically on server startup.
- AIT checks the checkpoint, project, branch and HEAD, plan and dependencies, targets, references, project configuration and write journal. Request a new plan if files changed externally, records disagree or a legacy plan has no verifiable checkpoint. Recovery fixes may only write original targets.
- The stored plan is used again; **the planner is not called**, so there is no planner cost.
- Only plan tasks that failed, were skipped or were cancelled are run again. Tasks that already succeeded are not
  repeated, and dependencies on them count as met.
- After that, verification (build/reviewer) and the wrapper run again over the whole thread result. Old fix tasks that
  did not succeed are marked *Skipped* because the new verification replaces them.
- Everything is recorded in the same thread; the count shows in *Retries* in the time & token panel.
- Useful after a rate limit, after adding an Executor node that did not exist yet, or after fixing a model
  configuration.

## Login for testing

When the application asks for a login, the end of the answer holds **🔐 Tester needs a login**. Reply in the same chat:

```
login admin secret123
```

AIT right away runs the testing of that thread again with that account and replies with the new testing result. The
login is remembered for the chat session (8 hours, in memory), so the next threads are not asked again. The password is
not written to disk and never sent to a model (the tester only sees `{{password}}`), but it does stay in your chat
history — use a test account. Details: [Login](07-cara-kerja.md#login).

## Testing again

Thread detail → **🧪 Test again** (a *Completed* thread made with Auto Testing that has a UI/API testing plan) runs the
scenarios of the testing plan again against the running application, without the planner and without changing code.
Useful when the application was not running at the first testing or had to be restarted to load the change. Its modal
has optional **username & password** fields for applications that need a login (used once, not stored). Its progress
shows in the *Testing* card and the thread activity (not in the CLI).

## Follow-up tests

When the Tester suggests **follow-up tests** (e.g. approve level 1, edit before approving), the final answer lists them
numbered. Run one by replying `run follow-up test <number>` (or `jalankan test lanjutan <number>`) in the same chat, or
with the **Run** button in the *Testing* card of the thread page. The tester uses the project's test accounts and the
values it remembered from earlier steps (e.g. a document number), and can then suggest the next step again. Details:
[Follow-up tests](07-cara-kerja.md#follow-up-tests-and-values-between-steps).

To choose the account of each role and the form values yourself, reply `create scenario for follow-up test <number>`:
AIT writes an Excel file in `.aithread/testing/`. Fill in its yellow cells, save it, then reply `run scenario <name>`
(the first time per project: `run scenario <name> agree`). The Indonesian versions of these commands are recognized too
(`buat skenario test lanjutan <number>`, `jalankan skenario <name> setuju`) —
[Display language](02-konfigurasi.md#display-language). Details:
[Multi-step scenarios](07-cara-kerja.md#multi-step-scenarios-excel).

## Project unit tests

When a project has tests (xUnit/NUnit/MSTest, jest/vitest/mocha, pytest, PHPUnit, JUnit, Go, Rust), the first thread
registers them in the project's **unit test catalog**, and from then on every thread runs the tests related to its change
before and after changing the code. A test that passed before and fails afterwards (a regression) is fixed in the
**code**, not by weakening the test. The catalog is shared by every developer of that project (see
[Unit tests](07-cara-kerja.md#unit-tests)).

Example prompts:

| Prompt | What happens |
|---|---|
| *"Add a member discount to OrderService, write its unit tests"* | The planner designs the test cases (title, scenario, values), executors write the code and the test file in parallel, AIT runs the new tests after the build, and the new tests join the catalog with a `UT-…` number. Without the words "unit test", new tests are only made when the project setting is *Automatic for business logic changes*. |
| *"Run all unit tests"*, *"run the tests of the order module"* | No code change: AIT runs the tests, then the Wrapper explains the result. |
| *"Why does UT-0012 fail? fix it"* | The planner runs that test with `run_tests`, reads the code, then plans the fix. |
| *"Remove the PDF export feature"* | The tests of that feature are marked *obsolete* with the reason and are not run anymore. Confirm their removal in Project > Detail → Unit tests. |

- Catalog tests that do not exist in your repository yet (made by another developer and not pulled by you yet, or
  deleted) are restored automatically before the planner runs and show up as new files in `git status`. Commit those
  files, or when the deletion was on purpose, mark the test obsolete.
- Tests that need a database, network or config that does not exist on your machine show as *skipped* with the reason,
  not as failed.
- With an active **Tester** node, a failing test is diagnosed first (wrong code, a wrong new test, or the environment)
  before it is fixed. Without a Tester, AIT fixes the code under test directly.

## Undoing file changes (rollback)

Thread detail → **↩ Undo file changes** returns every file this thread changed to its state before the thread ran.

How it works:

1. **Before** an executor writes a file for the first time in a thread, its original content is stored in the database
   as it is (byte for byte, including encoding and line endings). A file that did not exist is recorded as "did not
   exist". Later writes in the same thread (fix rounds, retries) do not overwrite this record.
2. **After** every write, the fingerprint (SHA-256 hash) of the content AIT wrote is recorded too. A file the thread
   deleted or moved (`delete`/`move` tasks) is recorded as "deleted by the thread". An `extract` task records its source
   and target files like a regular write.
3. This button opens a preview per file:
   - *Returned to the original content*: the file's current content is still exactly this thread's result, or the file
     was deleted/moved by this thread and its old path is still empty.
   - *Deleted*: the file was created (or moved to this path) by this thread and its content has not been changed by
     anyone else.
   - *Already the same as the original*: nothing to do.
   - *Changed again*: the file was edited after this thread (by you or another thread), or deleted.
4. **All or nothing**: when even one file is *Changed again*, the undo is refused and **no file is touched**. Revert that
   file by hand (e.g. with git), or undo the newer thread first, then try again.
5. After it succeeds, the thread status becomes *Changes undone*. That thread cannot be retried or undone again. In the
   [unit test catalog](07-cara-kerja.md#unit-tests), new tests added by that thread are removed and tests it marked
   obsolete are active again.

Limits:

- Only while the thread is not running.
- Only covers files AIT wrote, deleted or moved, not other changes (e.g. build output). Tests
  [restored automatically](07-cara-kerja.md#restoring-lost-tests) before the planner are not undone either: they are not
  part of the request.
- A folder that becomes empty after a file made by the thread is deleted is deleted too.
- Threads that ran before this feature existed have no records, so they cannot be undone.

## Running a prompt without a CLI

The *Run prompt* card in the Dashboard is hidden for now. To test a node configuration without a CLI, send
`POST /api/threads` with the body `{ "projectId": <project id>, "prompt": "…" }`; the reply is a thread id that can be
followed at `/Thread/Detail/<id>`.

## Running a prompt from Telegram

While the laptop is left running, send prompts from your phone through a private Telegram bot. Choose the project with
`/projects`, then send a plain text message: the bot shows the thread status updated live (plan, each task, a *Cancel*
button) and sends the wrapper summary when it is done; `/diff` shows the file changes. Setup and the command list are in
[Prompts from Telegram](11-telegram.md).

## Sessions outside a project

AIT only orchestrates sessions opened inside a project: a folder holding `.git` or a build file (`.sln`, `pom.xml`,
`package.json`, `go.mod`, etc.), or one of its sub-folders. The project's language is not limited. On the first prompt
of a session, AIT checks its working directory:

- **a project marker exists** → the project is registered (when it is not yet) and every prompt of that session is
  orchestrated;
- **no marker** → the session is **ignored**: prompts are forwarded straight to 9router, the CLI works as a plain agent,
  and no thread, project or memory is recorded. For example an empty folder where you only ask for a text file. The
  dashboard log shows
  `Session xxxxxxxx (…) is not part of a project (the reason) — the prompt skips orchestration and is passed through directly.`

A parent folder that only holds several projects (e.g. 4 repos side by side) is ignored too because it is ambiguous;
the log names the projects inside it. Open the CLI session inside one of them. Want a folder without a marker to be
orchestrated and have memory anyway? Register it by hand in the Project menu (*Register manually*).

The decision for an ignored session is checked again after about 5 seconds, so as soon as you add `.git` or a build
file, the next prompt is recognized.

## Several projects at once

Sessions from different projects may run at the same time (e.g. 4 CLI sessions in 4 projects, or a mix of Java, Node
and .NET). Each thread is bound to its own project root, project memory is kept apart, and the *Max parallel* limit of
each node is shared between all threads.

## Checking another folder or project

Name its full path in the prompt, e.g. *"check the structure of `D:/project/otherproject` and compare it with this
project"*. The planner may **read** (list folders, search text, read files) outside the project root, so it can answer
from there. When you ask for a **change** in another folder, the planner may create tasks with absolute paths; the
thread first stops and asks permission for that folder (its repository/project root), see
[Developer permission](#developer-permission). System/program folders and credential files are never changed.

## Developer permission

AIT stops and asks before doing something beyond the usual limits:

| Action | Permission target |
|---|---|
| Changing files outside the project folder | that folder's repository/project root (or the folder) |
| A `run_command` that may change something (POST/PUT/DELETE, writing files, installs, `git commit`, shell operators `;` `&&` `>`, …) | the exact command text, or a pattern (`npm install *`) |
| `start_process` (a background process: dev server, watcher) | the exact command text, or a pattern |
| `curl` GET/HEAD or `web_fetch` to a host other than localhost | `host:port` (one permission for both) |
| Creating a new branch | the repository + branch |
| Opening a pull/merge request | the repository + `base<-head` |
| Committing the thread's files | the repository root |
| Pushing the branch | the repository + `remote/branch` |

The reply is a numbered card, answered in the CLI (or Telegram) or with the buttons on the thread detail page:

```
🔐 AIT asks for permission
- Run a command `curl -X POST http://localhost:5000/api/orders` — …
1. Allow once — for this action only
2. Always allow — saved on this machine for this project
3. Deny
4. Always allow the pattern `curl -X *` — only when the command is safe to pattern
5. Allow all commands in this project — command permissions only
```

Reply numbers stay the same when some options are unavailable. For example, without a pattern option, allow all commands is still `5`.

Reply `1`/`once`/`allow once`, `2`/`always`, or `3`/`deny` (Indonesian words work too). Any other reply counts as a
denial and reaches the planner as an instruction. **Always** permissions are kept per machine + project + target and
can be revoked in Project > Detail → **AIT permissions**. A push to `main`/`master`/`production`/`release/*` is
always asked (no always option).

**Pattern permissions.** For a command that is safe to pattern, the card offers option **4. Always allow the pattern**,
e.g. `npm install *` (reply `4`/`pattern`/`pola`). A pattern allows single commands starting with the same words — no
pipe, shell operator, `$()` or backtick; a combined command still needs an exact permission. Commands that delete or
move files, wrap another command (`sudo`, `bash -c`, `xargs`, …), publish (`push`, `publish`, `deploy`) or change the
git repository are never offered a pattern. Patterns can also be added by hand in the **AIT permissions** card (*Add a
command permission*).

**All-commands permission.** For a command permission (`run_command`, `start_process`), the card also offers option
**5. Allow all commands in this project** (reply `5`/`all`/`semua`). AIT saves the command grant `*`: no command in that
project is asked again, combined commands, deleting/moving files, `git push` and `npm publish` included. Still in force:
a command naming a credential file is refused, and outside hosts (a single `curl`/`web_fetch`), files outside the project, and
the commit/push of a finished thread keep their own permissions. The option is offered too for a command too long to
save as an *always* permission (over 800 characters). Revoke it in Project > Detail → **AIT permissions** (badge
*all commands*), or add it by hand with the target `*`.

**Read-only commands** run without asking: `curl` GET/HEAD to localhost (also with `| jq`), `git status/log/diff/show/…`,
`ls`/`cat`/`head`/`grep` (without `-r`), and version checks (`dotnet --info`, `node -v`, `npm ls`). A command
naming a credential file is always refused, and the output is masked like a file's content.

**Commit & push** only when you ask for it (e.g. *"change the greeting, then commit and push"*, or *"commit and push
this change"* after a few threads). AIT commits only the files the thread wrote after verification passes (at least one
check proved the change works), with a message in the repository's style, then pushes to the branch's upstream (or `origin`)
without `--force`. When verification fails or crashes, commit/push is not offered, including when asked again in a later chat turn.
The Planner only gets the publish option when the thread's original prompt explicitly asks for the Git action. Chat
history and permission replies do not enable it; requests to run or check a local app do not need publishing.

**Branch & pull request.** Ask to *"create branch `feature/x`"* or *"open a PR"* along with the commit/push. AIT creates
a new branch from the current one (`git switch -c`; an existing branch is never reused and uncommitted changes move
along), commits, pushes with `--set-upstream`, then opens the PR with `gh` (GitHub) or `glab` (GitLab) when installed.
When the CLI is missing or fails, the answer carries the compare/MR link (GitHub, GitLab, Bitbucket, Azure DevOps) to
open yourself. The default base is the remote's default branch. The *Create a branch* and *Open a pull request*
permissions can be *always*.

**Reading the web (`web_fetch`).** The planner can read library/API docs, web pages, or an endpoint's response over HTTP
GET. HTML becomes Markdown text, JSON is pretty-printed, binary files are refused, and the output is capped at about
24,000 characters and masked. localhost runs at once; another host asks for the host permission (`host:port`, the same
permission as `curl`), and a redirect to another host is checked again. Turn it off in Settings → *The planner may read
web pages & APIs*.

**Background processes (`start_process`).** For an investigation that needs a running server (e.g. *"run `npm run dev`
and check the response of `/api/users`"*), the planner can start a process in the background, wait until a localhost
URL answers or some text shows up, then read its output (`process_output`) and stop it (`stop_process`). It always asks
for the command permission (or a pattern), runs at most 3 processes per thread, and all of them are stopped
automatically once the plan is submitted, when the thread completes/fails/is cancelled, or after 30 minutes. It follows
the *The planner may run commands* setting.

## Follow-up conversation

Every turn, AIT sends the planner up to the last 12 messages of the conversation (cut when long) and the project's
memory index. So "now add it to the detail page too" is understood without repeating the context.

The planner also sees the files already changed by earlier threads in this chat, per module. *"Test this change"* or
*"review the earlier one"* refers to those changes, not to changes from another CLI session in the same folder. When
this chat has already changed several modules, the planner asks which module (or all) — see
[Referring to earlier changes](07-cara-kerja.md#referring-to-earlier-changes).

Now and then the planner asks back, for example when a request can be read two ways with very different results. AIT's
reply is then a numbered question (thread status *Waiting for an answer*); type the number of your choice or your
answer as the next prompt, and the same thread continues. See
[Questions from the planner](07-cara-kerja.md#questions-from-the-planner).
