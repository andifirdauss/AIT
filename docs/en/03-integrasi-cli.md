# 3. CLI integration

AIT is not tied to one coding CLI. Any CLI whose base URL can be changed can use AIT, as long as it sends one of the
four request formats below. 9router translates it to any provider (Claude, GPT, Gemini, …), so the model in use does
not have to match the CLI's "language":

| Format | AIT endpoint | Example CLIs |
|---|---|---|
| Anthropic Messages | `POST /v1/messages` | Claude Code, oh-my-pi (`anthropic-messages`), opencode (`@ai-sdk/anthropic`) |
| OpenAI Chat Completions | `POST /v1/chat/completions` | Qwen Code, Cursor, Continue, oh-my-pi (`openai-completions`) |
| OpenAI Responses | `POST /v1/responses` | Codex CLI |
| Gemini native | `POST /v1beta/models/{model}:generateContent` and `:streamGenerateContent` | Gemini CLI |

The orchestration rules are the same for every CLI: a request is orchestrated when it carries `tools`, its last message
is from the user (not a tool result), and its session comes from a project, i.e. a folder holding `.git` or a build file
(`.sln`, `pom.xml`, `package.json`, `go.mod`, etc.; see [Session check](07-cara-kerja.md#2-session-check-project-or-not)).
The reply is sent in the CLI's own format (stream or non-stream). Other requests, including every prompt from a session
outside a project (an empty folder, a notes folder, etc.), are forwarded to the same 9router endpoint with the
passthrough model, so the CLI keeps working as usual there, without memory.

The model name the CLI sends is ignored on passthrough and shown as it is on orchestrated replies; the model really used
is decided by Setting *Passthrough model* and the Nodes.

## My Tasks in the terminal

`aithread task add "Check the failed invoice export"` saves the note without calling an AI model. If AIT is not running, the note goes into the same local store without classification. When AIT is running, a recognized working folder can set the repository and project; an ambiguous app is left unspecified.

Interactive `aithread chat` shows the number of unfinished tasks on submission. For omp and OpenCode v2, enable **Full AIT** and reopen the CLI. The notice contains no task titles, stays hidden at zero, and is not passed into headless output or model messages. CLIs without an interactive adapter do not show the notice.

## Through the CLI menu

The recommended way. The **CLI** menu has cards for Claude Code, oh-my-pi, Codex CLI, Gemini CLI, opencode and Qwen
Code; the same *Global* switches are also in Setup → the *Point a coding CLI to AIT* step. All cards work the same way:
AIT only writes/removes its own entries, a backup of the original file is kept once as `*.aithread-backup`, and a file
that only holds AIT's entries is deleted when the switch is turned off. When *Proxy API key* is filled in, its value is
written too (empty = `aithread-local`). The proxy URL that is written is set in the *AIT proxy URL* field at the top of
the page; *What will be written* shows a preview.

| CLI | File | Scope | How to use it |
|---|---|---|---|
| [Claude Code](#claude-code) | `~/.claude/settings.json`, or `<project>/.claude/settings.local.json` | global + per project | open a new session |
| [Codex CLI](#codex-cli) | `~/.codex/config.toml` (or `$CODEX_HOME`) | global | `codex --profile aithread` (`-p aithread`); plain `codex` keeps its original provider |
| [Gemini CLI](#gemini-cli) | `~/.gemini/.env`, or `<project>/.gemini/.env` | global + per project | choose *Use Gemini API Key* in `/auth` |
| [opencode](#opencode) | `~/.config/opencode/opencode.json` (or an existing `opencode.jsonc`) | global | choose `aithread/aithread` with `/models` |
| [Qwen Code](#qwen-code) | `~/.qwen/settings.json` | global | choose the *AIT* model with `/model` |
| [oh-my-pi](#oh-my-pi) | `~/.omp/agent/models.yml` | global | choose the `AIT/AIThread` model with `/model` |

Turning on Claude Code or Gemini CLI globally asks for confirmation, because all their sessions then go through AIT. A
CLI without a card can still be used: point its base URL to AIT by hand (see [Other CLIs](#other-clis)).

## Claude Code

Claude Code reads environment variables from the `env` block in `settings.json`. AIT uses three (plus one optional)
variables:

| Variable | Value | Function |
|---|---|---|
| `ANTHROPIC_BASE_URL` | `http://localhost:5225` | Every Claude Code request is sent to AIT instead of Anthropic. |
| `ANTHROPIC_AUTH_TOKEN` | The proxy API key, or `aithread-local` when empty | Sent as `Authorization: Bearer`. Your Anthropic credentials are not sent to the proxy. |
| `API_TIMEOUT_MS` | `1800000` (30 minutes) | One thread can take several minutes; the Claude Code default (10 minutes) can be too short. |
| `ANTHROPIC_CUSTOM_HEADERS` | `X-AIThread-Project: <project root folder>` | Only for the per-project scope. Binds the session to the right project. |

### Per project

Only Claude Code sessions opened in that project go through AIT.

1. **Project** → *Browse…* → find the project folder (navigate folders or *Scan* sub-folders; project folders are
   marked with their stack or <kbd>git</kbd>) → tick it → *Register selected*. You can also paste a folder path in the
   field, then *Register*. A project is also registered automatically on the first prompt that comes from a session in
   the project folder.
2. Fastest: in the **Project** table, turn on the switch in the **AIT** column of that project (turn it off to revert).
   The switch uses the default proxy URL (the application's http address).
3. Or through the **CLI** menu → the *Claude Code* card → turn on the project's switch in the *Per project* list.
4. Open a new Claude Code session in that project for it to take effect.

The file written: `<project folder>/.claude/settings.local.json`, with the project folder = the project's root folder
(shown in the status box). `settings.local.json` is Claude Code's local setting and is usually *gitignored*.

> Claude Code reads `.claude/settings.local.json` from the folder you run it in. When you usually open Claude Code in a
> sub-folder of the project or in another folder, use the [manual way](#manual) and put the file in that folder.

### Global

Every Claude Code session on this computer goes through AIT. In the **CLI** menu, turn on the *Global* switch on the
Claude Code card (there is a confirmation). The file written: `%USERPROFILE%\.claude\settings.json`. Sessions outside a
project are still forwarded as they are, as explained at the start of this chapter.

### Shown status

| Status | Meaning |
|---|---|
| ✓ Claude Code already points to AIT | `ANTHROPIC_BASE_URL` in the file is the same as the proxy URL. |
| `Current ANTHROPIC_BASE_URL: … (not AIT)` | The file points somewhere else (e.g. straight to 9router). *Apply* overwrites it. |
| Not pointed yet | There is no `ANTHROPIC_BASE_URL` yet. |

Before the first change, the original file is backed up **once** as `settings.json.aithread-backup` /
`settings.local.json.aithread-backup`. Other keys in the file (model, hooks, etc.) are not changed, and your own
`ANTHROPIC_CUSTOM_HEADERS` is not overwritten.

AIT also adds `permissions.deny` rules for credential files (`Read(//**/*.pem)`, `Read(//**/.npmrc)`, `Read(~/.ssh/**)`,
`Read(~/.aws/**)`, etc.), so Claude Code itself does not read them. Your own permission rules are not touched. The full
list is in [Security & privacy](12-keamanan.md#blocked-credential-files).

### Manual

Add this to `.claude/settings.local.json` in the folder where you run `claude` (or to `~/.claude/settings.json` for
global):

```json
{
  "env": {
    "ANTHROPIC_BASE_URL": "http://localhost:5225",
    "ANTHROPIC_AUTH_TOKEN": "aithread-local",
    "API_TIMEOUT_MS": "1800000",
    "ANTHROPIC_CUSTOM_HEADERS": "X-AIThread-Project: D:\\Source\\MyApp"
  }
}
```

- Replace `aithread-local` with the proxy API key when you filled one in in Setting.
- `ANTHROPIC_CUSTOM_HEADERS` is optional. Without this header, AIT decides the project from the session's working
  directory (that folder or a parent folder). Another option: `X-AIThread-Cwd: <folder>` to set the working directory.
  The old `X-AIThread-Solution` header (a `.sln` path) is still accepted; its folder is used as a hint for the project.

To revert by hand, remove the keys above (and the `X-AIThread-Project` header, or `X-AIThread-Solution` from an old
version), or restore from the `*.aithread-backup` file.

### Context Keeper for /clear

A long Claude Code session is expensive because **every request reads the whole context again**. `/clear` makes the
context small again, but the thread of work is lost. This hook bridges the two, and applies to **every** Claude Code
session in its scope — including sessions that are not pointed to the AIT proxy:

1. You run `/clear`. The `SessionEnd` hook (reason `clear`) sends the location of the old session's transcript to AIT,
   which answers right away and works in the background.
2. AIT condenses the transcript: your prompts, the reply text, one line per tool call, tool errors and `/compact`
   summaries (tool results, thinking and sub-agents are skipped; at most 60,000 characters). The Context Keeper (the
   Context Keeper node, or the Wrapper) writes a session summary from it, together with the summary the old session
   itself used.
3. The `SessionStart` hook (source `clear`) of the new session in the same folder waits for the summary (±40 seconds at
   most) and inserts it as `additionalContext`. Claude Code continues from that summary with a small context.

The next `/clear` builds the summary from the previous summary plus the latest session, so the flow stays connected.

**Installing**: **CLI → Claude Code card → Hook: Context Keeper /clear & secret restorer** → choose the scope (Global is
recommended so it applies in every project) → **Install hook**. What is written to the settings file (your other hooks
are not touched):

```json
{
  "hooks": {
    "SessionEnd": [
      { "matcher": "clear", "hooks": [ { "type": "http", "url": "http://localhost:5225/api/hooks/claude/session-end", "timeout": 5 } ] }
    ],
    "SessionStart": [
      { "matcher": "clear", "hooks": [ { "type": "http", "url": "http://localhost:5225/api/hooks/claude/session-start", "timeout": 60 } ] }
    ],
    "PreToolUse": [
      { "matcher": "Edit|MultiEdit|Write|NotebookEdit|Bash", "hooks": [ { "type": "http", "url": "http://localhost:5225/api/hooks/claude/pre-tool-use", "timeout": 10 } ] }
    ]
  }
}
```

The `PreToolUse` hook is the **secret restorer**. The model only sees secrets as `{{AIT_SECRET:…}}`
([Security & privacy](12-keamanan.md)). Before Claude Code runs an Edit/Write/Bash that holds a placeholder, AIT replaces
it with the real value, and Claude Code still asks for your confirmation. A placeholder AIT does not recognize stops
that tool, so it is not written to a file as it is. A hook installed by an old version (without `PreToolUse`) is marked
*old version*; click **Install hook** again to update it.

The hook applies to Claude Code sessions opened after it is installed. **Remove hook** deletes AIT's entries only.

Notes:

- After `/clear`, Claude Code waits for the summary (usually a few seconds, depending on the Context Keeper model). When
  AIT is down or the summary is not done within 40 seconds, the new session still starts without a summary.
- The old and new sessions are matched by working directory. When two sessions in the same folder are `/clear`ed at the
  same time, the summaries can be swapped.
- The transcript content (condensed) is sent to the Context Keeper model through 9router. AIT only reads transcripts
  inside `~/.claude/projects`.
- Claude Code's own automatic `/compact` summary is not replaced; this hook only works on `/clear`.

### Claude Code notes

- While it points to AIT, that Claude Code session does **not** use your Anthropic account; every model comes from
  9router.
- The usage returned for orchestrated answers is an estimate of the context size, reported as `cache_read_input_tokens`
  (`input_tokens` = 0). Claude Code still counts the remaining context correctly, while cost trackers that read the
  transcript (burn rate, ccusage, etc.) do not count it as full Opus input.
- A system environment variable with the same name can clash with this setting. When the results are not as expected,
  check `ANTHROPIC_BASE_URL` in your Windows environment.
- Claude Code (Node.js) does not trust the ASP.NET Core development certificate; use an **http** proxy URL.

## Codex CLI

Codex does not allow providers in a project's `.codex/config.toml`, so it is global only. This block is added at the end
of the file (Codex only uses `wire_api = "responses"`; `stream_idle_timeout_ms` is lengthened because an orchestrated
thread can stay quiet for minutes):

```toml
# >>> AIThread (dikelola otomatis, lepas lewat menu CLI) >>>
[model_providers.aithread]
name = "AIT"
base_url = "http://localhost:5225/v1"
wire_api = "responses"
experimental_bearer_token = "aithread-local"   # the proxy API key when filled in
stream_idle_timeout_ms = 1800000

[profiles.aithread]
model_provider = "aithread"
# <<< AIThread <<<
```

- Run `codex --profile aithread` (`-p aithread`) for a session through AIT; plain `codex` keeps its original provider.
- AIT refuses to write when there already is a `[model_providers.aithread]` / `[profiles.aithread]` made by you, or when
  `model_providers`/`profiles` is written as an inline table (`model_providers = { ... }`).
- Codex must use plain HTTP (not WebSocket) to this provider; that is the default for custom providers.

## Gemini CLI

AIT writes two variables in `.gemini/.env`, global or per project (HTTP is allowed because it is `localhost`):

```dotenv
# >>> AIThread (dikelola otomatis, lepas lewat menu CLI) >>>
GOOGLE_GEMINI_BASE_URL="http://localhost:5225"
GEMINI_API_KEY="aithread-local"
# <<< AIThread <<<
```

- The base URL only applies with *Gemini API Key* authentication; a Google login does not go through AIT.
- Gemini CLI reads only **one** `.env`: the first one found from the working folder upward (`.gemini/.env`, then
  `.env`), and only then `~/.gemini/.env`. A project with its own `.env` in the root hides the global switch — use the
  per-project switch for that project. A system environment variable with the same name also wins over `.env`.
- AIT refuses to write when the file already holds a `GEMINI_API_KEY` or `GOOGLE_GEMINI_BASE_URL` made by you; turn it
  into a comment first.
- A per-project `.gemini/.env` holds the proxy API key — make sure it is not committed.
- The Gemini endpoints are only `generateContent` and `streamGenerateContent` (`countTokens` etc. are not proxied), and a
  Gemini stream is always SSE (`alt=sse`, which Gemini CLI uses).

## opencode

The `aithread` provider (Anthropic format through `@ai-sdk/anthropic`) is added to `provider` in the global
`opencode.json`, with `timeout: false` so a long thread is not cut off. Global only, because a project's `opencode.json`
is usually committed. AIT refuses to write when the file holds comments (it cannot be rewritten without removing them)
or already has an `aithread` provider made by you. Choose `aithread/aithread` with `/models`.

## Qwen Code

The `aithread` model (OpenAI-compatible, `baseUrl` = `<proxy>/v1`) is added to `modelProviders.openai` together with
`env.AITHREAD_API_KEY`, with a 30-minute `generationConfig.timeout`. Global only, because Qwen Code replaces (instead of
merging) `modelProviders` from the project settings. The rules about comments and ids already in use are the same as
for opencode. Qwen Code's built-in stream lifetime limit (15 minutes, `QWEN_STREAM_MAX_LIFETIME_MS`) still applies.
Choose the *AIT* model with `/model`.

## oh-my-pi

Turn on the *Global* switch on the *oh-my-pi (omp) — provider AIT* card. AIT adds one provider to
`~/.omp/agent/models.yml` (global only; omp has no per-project `models.yml`), without touching other providers:

```yaml
# >>> AIThread (dikelola otomatis, lepas lewat menu CLI) >>>
providers:
  AIT:
    baseUrl: "http://localhost:5225"
    api: anthropic-messages
    apiKey: "aithread-local"        # the proxy API key when filled in in Setting
    models:
      - id: AIThread
        name: AIThread
        contextWindow: 1000000
        maxTokens: 32000
# <<< AIThread <<<
```

- Choose the `AIT/AIThread` model with `/model` in omp (or `omp --model AIT/AIThread`); the omp status bar shows
  `AIThread`. The original Anthropic provider stays available, so you can switch per session.
- An old block from a previous version (provider `aithread/aithread`) shows as not active in the CLI menu; turn the
  *Global* switch on again to replace it with `AIT/AIThread`.
- When `models.yml` already has `providers:`, the `AIT` entry is inserted below it with the same indentation. AIT refuses
  to write when `providers` is on one line (`providers: { ... }`), when there already is an `AIT` provider made by you,
  or when an old `models.json` that omp has not migrated yet still exists.
- Reapplying or reverting only replaces or removes the AIT-managed entry. Other providers, including 9router,
  are preserved even within the old block markers. If the markers are incomplete or the AIT entry is ambiguous,
  the configuration is left untouched.
- The project is still recognized from the working directory omp sends in every request.
- Tested with omp 18.4.4: omp sends `POST <baseUrl>/v1/messages?beta=true` with `Authorization: Bearer <apiKey>`. An
  `apiKey` value equal to the name of an environment variable is replaced with that variable's content.

## Other CLIs

A CLI without a card (Cursor, Continue, etc.) just needs to be pointed to the AIT endpoint of its format (the table at
the start of this chapter) with the proxy API key, or `aithread-local`, as the bearer token. Give it a long timeout
(±30 minutes), because one thread can take several minutes.

**Helping AIT recognize the session.** The working directory is looked up from the `X-AIThread-Cwd` header, then from
the request text: `Primary working directory:` (Claude Code), `<cwd>…</cwd>` (Codex), `I'm currently working in the
directory:` (Gemini CLI), or `Current working directory:` / `Working directory:` / `Current directory:` / `cwd:`. When
your CLI sends none of them, set the `X-AIThread-Cwd` header (or `X-AIThread-Project`). The session id is read from the
`X-AIThread-Session`, `x-claude-code-session-id`, `session_id` (Codex) or `x-session-id` header, from `prompt_cache_key`
(OpenAI), or from `metadata.user_id`; without a session id, the project decision is remembered per working directory.

## Progress in other CLI clients

Enable **Full AIT** locally through CLI or Setup. After saving the provider, AIT checks the CLI version and installs the matching adapter for omp 19+ or OpenCode v1/v2. Reopen the CLI and choose the AIT model. If the version is unknown or the adapter is protected, the provider stays configured; follow the instructions on the card. Re-enabling checks the adapter again without changing automatic delegation or project exclusions. Disabling Full AIT removes only the provider.

On server startup AIT backs up and updates recognized, compatible adapters that have not been edited locally. Check status with `aithread doctor` or `aithread doctor --json`. To install an adapter without changing providers, use `aithread skill install omp` or `aithread skill install opencode`.

If legacy files are unrecognized or modified, review the differences first. Run `aithread skill repair omp` only to authorize backup and replacement. `aithread skill rollback omp` restores the backup and pauses updates until `aithread skill install omp`. For OpenCode replace `omp` with `opencode`. Backups live under `%LOCALAPPDATA%\AIThread\agent\adapters`.

Compatible interactive adapters display the panel and handle `/progress` locally in that session. This applies to threads started through the AIT proxy or delegated by another provider through the skill. Regular conversations without an AIT thread and passthrough requests do not open a panel. Without an adapter, use the static summary and thread page.

After reopening the CLI, run `aithread doctor`. Load evidence means the adapter checked in, not that it received progress. Start an AIT thread and check again. Connection evidence requires a progress event from the local server and becomes stale after five minutes. Compatible omp and OpenCode v2 clients can show an interactive permission picker. **Always allow** covers only the displayed targets. Allowing all project commands requires separate confirmation under **Advanced options**.

The panel requires local AIT. The adapter follows the proxy address or the thread URL returned by the delegation command, not the most recent thread in the folder. Compatibility targets: omp 19.8.14 and OpenCode 2.4.6. OpenCode v1 and clients without interactive panel support still receive static text. Press `Esc` to close history without stopping the work.

## Terminal chat (`aithread chat`)

No coding CLI needed: `aithread chat` (or `AIThread.exe chat`) opens a chat in the terminal that runs the AIT pipeline
directly. `aithread` without arguments still opens the menu.

```
aithread chat [--project <name|path>] [--port <n>] [-c | -r [id]] [-p "<prompt>"] [-y]
```

- **Project**: `--project` is the name of a registered project or a folder inside one. Without `--project`, the chat
  uses the registered project whose root holds the current folder (the deepest one). When there is none, the chat
  shows a list to pick from.
- **Server**: the chat uses the AIT instance running on that port (`--port`, by default the menu's port). When none
  runs, AIT is started in the tray like `aithread tray` and waited for up to 30 seconds. The chat never runs the server
  in its own process.
- **Threads and sessions**: every prompt becomes one thread with the *Dashboard* source, and all prompts of one chat
  belong to one **session** (`chat:<id>`, its short id shows in the banner). The planner reads the earlier turns of the
  session: the latest context keeper summary plus the turns after it. A planner question waiting for an answer is
  answered by just typing the next prompt, and the same thread goes on.
- **Resuming a session** (like `--continue`/`--resume` in oh-my-pi): `aithread chat -c` resumes this project's most
  recent session (a new one when there is none yet); `-r <id>` resumes that session (the short id or its start); `-r`
  alone opens the list of sessions to pick from. Inside the chat: `/resume [id]` switches to another session, `/new`
  starts a new session, and `/project` starts a new session too. On resume, the chat shows the session's last 5 prompts
  with their result. The `-p` mode uses a session too: its first line names the session id, so a following `-p` can
  use `-c` or `-r <id>`.
- **[Progress](04-penggunaan.md#reading-the-output-in-the-cli)**: a transient panel shows stages, timing and a timeline. When it clears, the answer and check results remain. Use `/progress` in this session to review the run without sending a prompt.
- **Permissions**: the rules are the Dashboard's. A thread stops only when the planner asks for permission, e.g. to
  write outside the project folder, run a command, or commit/push. Below the permission card a list of choices
  appears, chosen with `↑`/`↓` and `Enter`. A choice can also be picked at once with its letter: `y` once, `a` always,
  `p` always for the pattern, `s` always for every command, and `n` deny; the digits `1`–`5`, as in the CLI, work too.
  The last choice (*Later*) or `Esc` leaves the request waiting, to answer on the thread page. When the thread page answers first, the card closes
  and the chat follows the thread that goes on.

**Keys at the prompt:** `Enter` sends. `Shift+Enter`, `Alt+Enter`, `Ctrl+J`, or a trailing `\` start a new line; pasted
text stays one prompt. A paste of more than 10 lines or 1000 characters folds into a `[Paste #N, +L lines]` /
`[Paste #N, C chars]` marker (the limits of oh-my-pi) that is deleted as a whole; on send, the marker is replaced by
the pasted text again. `↑`/`↓` go through the history. `Esc` clears the input, and `Ctrl+C` on an empty prompt quits.
**While a thread runs:** press `Ctrl+C` twice to cancel the thread, `Esc` to detach (the thread goes on in the
background), or type `/progress` then `Enter`. In history use `↑`/`↓` to scroll and `Esc` to close without detaching.

**Command list.** Typing `/` at the start of the prompt opens the list of commands with their description, filtered
as you type (`/pro` shows `/project` and `/progress`). `↑`/`↓` choose, `Tab` completes the command name, `Enter` runs the chosen command, and
`Esc` closes the list. Text starting with `/` that matches no command is sent as an ordinary prompt.

| Command | What it does |
|---|---|
| `/help` | help on commands and keys |
| `/project [name]` | switch project (no name: pick from the list) |
| `/cancel` | cancel the last thread while it runs |
| `/retry` | run the failed tasks of the last thread again |
| `/open` | open the page of the last thread in the browser |
| `/progress` | view the current or last AIT thread in this session |
| `/clear` | remove the image attachments |
| `/resume [id]` | resume another chat session (no id: pick from the list) |
| `/new` | start a new chat session |
| `/exit` (also `/quit`) | quit |

**Images.** `Alt+V` attaches the image on the Windows clipboard: a screenshot or browser image, or an image file
copied in Explorer. Typing `@path/image.png` followed by a space or `Enter` attaches a file; the path is relative to
the current folder, and a path with spaces is written `@"C:\My Shots\a.png"`. Image files **dragged onto the
terminal**, or pasted text that is nothing but paths of existing image files, become attachments right away too. Text
that only mentions an image stays text.

`Ctrl+V` in the chat pastes the image when the clipboard holds one, and the text otherwise. Windows Terminal and the
VS Code terminal, however, use `Ctrl+V` to paste text themselves, so the key never reaches the chat; when the clipboard
holds only an image, nothing happens. To make `Ctrl+V` handle images too, pass the key on to the application:

- **Windows Terminal** (`settings.json`, the `actions` section): `{ "command": "unbound", "keys": "ctrl+v" }`.
  PowerShell still pastes with `Ctrl+V` because PSReadLine reads the clipboard itself; cmd.exe does not.
- **VS Code** (`keybindings.json`):
  `{ "key": "ctrl+v", "command": "workbench.action.terminal.sendSequence", "args": { "text": "\u0016" }, "when": "terminalFocus" }`. Each attachment inserts `[Image #N]` at the cursor, and the
list shows below the input. Deleting the marker removes its attachment. On send, the markers are numbered again in
the order they appear, so `[Image #N]` is the Image N the planner sees. `@` tokens that are not image files (e.g.
`@src/A.cs`) stay text.

| Rule | Limit |
|---|---|
| Count | at most 6 images per prompt |
| Size | at most 6 MB per image |
| Format | png, jpg/jpeg, gif, webp, checked from the file content (not the name) |

An image that breaks a rule is refused with a message and not attached.

**Non-interactive (`-p`).** `aithread chat -p "fix the typo in the README" --project AIT` runs one prompt for scripts
or CI. Image `@path` tokens in the prompt are attached. Progress is printed as plain text to stdout and errors to
stderr, and the answer is printed at the end. `Ctrl+C` cancels the thread and waits until it stops. `-y` answers
permission requests with *once*.

| Exit code | Meaning |
|---|---|
| 0 | the thread completed |
| 1 | the thread failed or was cancelled, or the server could not be started |
| 2 | wrong arguments, or no project found |
| 3 | the thread waits for permission and `-y` was not given (the thread keeps waiting; its page link is printed) |

**Commands for scripts and AI agents.** `-p -` reads the prompt from stdin, so a long prompt avoids the shell's quoting
and length limits. The commands below accept `--json` and print one JSON document on stdout:

| Command | What it does |
|---|---|
| `aithread chat -p - --detach --json` | starts the thread and exits at once, printing `threadId`, `session`, `url`. The thread keeps running on the server after the process ends |
| `aithread thread wait <id> [--timeout s]` | waits for a thread (default 240 seconds; a commit/push step can add up to 60). Exit 0 completed, 1 failed/cancelled, 3 waiting for permission or an answer (`waitingFor`), 4 still running, run it again |
| `aithread thread approve <id> once\|always\|deny` | answers a permission request |
| `aithread doctor [--start]` | prerequisites, server, setup, this folder's project, and the next step (`fixes`) |
| `aithread setup auto` | creates the nodes from the installed official CLI (Claude Code → Gemini CLI → Codex). Skipped when the nodes are complete |
| `aithread project add [path]` | registers a folder as a project |

Because waiting happens in short repeatable steps, this works with any CLI, including those whose shell tool has a time
limit or cannot run a command in the background.

## Claude Code plugin (AIT as a skill)

Claude Code keeps the model you choose. To let hooks ask the agent to delegate code changes to AIT, turn on
**Setting → Proxy & orchestration → Automatic CLI delegation**. It is **off by default**, including after upgrading
if you have not enabled it. This setting applies to all AIT delegation hooks on this computer, not to a proxy/provider
connection you selected or to `aithread chat`. When the session already uses AIT's proxy, the hook stays silent.

```
/plugin marketplace add andifirdauss/AIT
/plugin install aithread@aithread
```

The plugin lives in `integrations/claude-plugin/aithread`: the `aithread-orchestrator` skill and one hook.

- **When on:** for code changes, the agent can send a brief with `aithread chat` without asking on every request. The
  hook can also refuse direct file edits in a ready project. Permission cards *after* the thread starts still go to
  the developer; the plugin does not use `-y`.
- **When off or AIT is unreachable:** the updated hook does not inject instructions, suggest installing AIT, or block
  edits. `aithread skill off [path]` excludes a project; `aithread skill on [path]` removes that exclusion without
  turning on the global setting.
- **After upgrading:** the new server keeps old hooks silent while connected and the setting is off. Update the Claude
  Code plugin or rerun `aithread skill install <cli>` (or `all`) to refresh old skill and hook copies, including to
  stop old hooks from suggesting AIT while the server is offline. Reopen the CLI session afterward.

Limits:

- Windows x64 only. On other systems the plugin stays silent.
- `Bash` is not blocked, so the rule against writing files through the shell is only an instruction in the skill.
- SQL Server LocalDB does not come with npm. `doctor` says how to install it, and the developer does that step.
- Without a signed-in official CLI, 9router has to be connected on the Setup page, because the API key is typed there.
- `cli:` nodes keep their limit of 180 seconds without output, most noticeable with Codex, which does not stream its answer.

### Other CLIs

The same skill and hook are available for other CLIs with one command, which does not need AIT installed first:

```
npx -y aithread skill install all      # the CLIs that have been used on this computer
npx -y aithread skill install gemini   # or one at a time: codex, gemini, opencode, qwen, omp
aithread skill uninstall gemini        # removes it again; your own hooks are not touched
```

| CLI | Skill | File edit enforcement | Notes |
|---|---|---|---|
| Codex CLI | `~/.agents/skills` | `apply_patch` hook in `~/.codex/hooks.json` | New hooks must be approved: open Codex, `/hooks`, approve the two AIT hooks. Until then only the skill is active |
| Gemini CLI | `~/.agents/skills` | `write_file`/`replace` hook in `~/.gemini/settings.json` | |
| opencode | `~/.agents/skills` | plugin `~/.config/opencode/plugins/aithread.js` | Native choices in interactive v2 terminals; v1 still uses text |
| Qwen Code | `~/.qwen/skills` | `write_file`/`edit` hook in `~/.qwen/settings.json` | |
| oh-my-pi | `~/.omp/agent/skills` | extension `~/.omp/agent/extensions/aithread.ts` | Native choices in interactive terminals |

They behave like the Claude Code plugin, including the single confirmation, `aithread skill off`, and the limits above.
A configuration file with comments is not written; AIT reports it. The old file is kept as `*.aithread-backup`. The
skill and hook script for clients other than omp and OpenCode can be updated by running `skill install` again after upgrading AIT.

#### Planner questions with a native picker

> Once Full AIT installs the adapter, reopen the CLI and choose the AIT model.

In interactive oh-my-pi and opencode terminals, planner questions with 2–4 options can use the CLI's native picker. Select with the arrow keys and Enter, or enter your own answer. AIT continues the same thread. If you dismiss the picker, reply with an option number or text in the same session before the question expires.

Without a compatible adapter or interactive UI, AIT still shows numbered options. Permission requests keep their existing approval flow.

**Roadmap:** connect the Claude Code and Codex pickers once answers from each UI have been verified to resume the original AIT thread. Reuse the terminal menu in `aithread chat` for planner questions, then evaluate Gemini CLI and Qwen Code.

## Official CLI as the model engine (no 9router)

This is for a developer who has no provider login in 9router, for example because a manager signed the company
account in to an official CLI directly. AIT runs that official CLI behind the scenes as a node's *model*.
Orchestration stays with AIT: planner, executor, reviewer, tester, wrapper and memory. As a result, recording stays
complete: the thread, its tasks, `ThreadFileSnapshot`, rollback, memory, git status and the business wiki.

| CLI | Node model | Models in the picker | Login by the account owner |
|---|---|---|---|
| Claude Code | `cli:claude:<model>` | `opus`, `sonnet`, `haiku`, `fable` | `claude` → `/login` |
| Codex CLI | `cli:codex[:<model>]` | `cli:codex` (Codex's default model) | `codex login` |
| Gemini CLI | `cli:gemini:<model>` | `auto`, `pro`, `flash`, `flash-lite` | `gemini` → `/auth` (e.g. *Login with Google*) |
| Antigravity CLI | `cli:agy:<model>` | what `agy models` lists for that account (e.g. `gemini-3.8-flash-high`, `claude-opus-4-6-thinking`) | `agy` → sign in with a Google account |

- **Node model:** the aliases follow the provider's newest model; any full name that CLI knows works too, e.g.
  `cli:claude:claude-sonnet-5` or `cli:codex:<model name>`. Installed CLIs appear in the model picker of the Node
  menu and the Setup preset, in the **Claude Code (CLI)**, **Codex (CLI)**, **Gemini (CLI)** or **Antigravity (CLI)**
  group.
- **Setup:** choose CLI models in the node preset, e.g. `cli:claude:opus` as the strong model and `cli:claude:haiku`
  as the cheap one (or `cli:gemini:pro` + `cli:gemini:flash`). When every active node uses `cli:`, the *Connect
  9router* step counts as done (not needed).
- **Login:** the login already on that computer is used. AIT never reads, copies or forwards the credentials. Usage
  counts on that account like any CLI usage, and the company's *managed* policy still applies.
- **How it runs:** every model call is one stateless CLI process in an empty working folder under
  `%LOCALAPPDATA%\AIThread\cli-work`, with the AIT agent's own system prompt. `SecretGuard` masks the prompt before it
  is sent.
  - **Claude Code:** `claude -p` stream-json; built-in tools off (`--tools ""`), no MCP, skill or saved session;
    `--setting-sources local`, so `~/.claude/settings.json` (hooks, an `ANTHROPIC_BASE_URL` pointing at AIT) and
    `CLAUDE.md` do not apply.
  - **Codex CLI:** `codex exec --json --ephemeral --sandbox read-only`; shell and web search off, `AGENTS.md` not
    read, system prompt through `model_instructions_file`; `--ignore-user-config`, so the user's `config.toml` (MCP,
    the `aithread` profile) does not apply, while the login (`auth.json`) and managed config still do. Images go
    through `--image`. Codex sends the answer whole (not in chunks).
  - **Gemini CLI:** `gemini --output-format stream-json`, prompt on stdin, system prompt through `GEMINI_SYSTEM_MD`;
    a `.gemini/settings.json` in the working folder denies every tool (empty `tools.core`), with no MCP, extension or
    `GEMINI.md`. Images cannot be sent through Gemini CLI: the model gets a note that images were left out.
  - **Antigravity CLI (`agy`):** `agy --input-format stream-json --output-format stream-json --disable-slash-commands
    --agent ait`. The workspace agent `.agents/agents/ait/agent.md` in the working folder has an empty tool list
    (`tools: []`) and `commandExecutionPolicy: off`, and its Markdown body is the AIT agent's system prompt. As a
    backup, `--settings` denies every permission action (`command(*)`, `read_file(*)`, `write_file(*)`,
    `read_url(*)`, `execute_url(*)`, `mcp(*)`). Input is text only, so images are replaced by a note. A Gemini model
    now and then still emits a native *function call*, which agy rejects; that call is tried again right away, up to
    3 times. agy saves every run as a conversation, so AIT deletes the ones its own calls made
    (`conversations/<id>.db`, `brain/<id>/`) once each call is done.
- **Loop guard:** a loopback base URL (AIT's own address, set by the CLI menu) is never used by a node's CLI: a
  loopback `ANTHROPIC_BASE_URL` / `OPENAI_BASE_URL` is dropped from the environment; for Codex, a `config.toml` whose
  top-level `profile`/`model_provider` is `aithread` is always skipped; for Gemini, when the `.gemini/.env` the CLI
  would read (or the environment) points at AIT, `GOOGLE_GEMINI_BASE_URL` is set to Google's official endpoint. AIT
  reads only the base URL key of that `.env`.
- **Planner/tools node/tester tools:** the CLI has no function calling for AIT. The tool list is written into the
  system prompt, and the model answers with `<tool_call name="…">{json}</tool_call>` blocks, which AIT turns into
  normal tool calls.
- **Errors:** not logged in, model unavailable, or usage limit reached become the same errors as 9router's. As a
  result, retries and fallback nodes (`FallbackNodeId`) keep working, and CLI nodes (of any CLI) and 9router nodes
  can be mixed.
- **A CLI pointed at AIT (CLI menu, global or per project):** there is no loop (see *Loop guard*).
  - Orchestrated requests go to the pipeline as usual.
  - Passthrough requests (session title, recap, `/compact`, sessions outside a project) are answered through the CLI
    when the passthrough model is `cli:`. The answer is sent in the client's own format (Anthropic/OpenAI/Gemini,
    JSON or stream).
  - That passthrough answer is **text only**: the client's tools are not offered. Tool calls and tool results already
    in the conversation come along as text, and the model is told that no tools are available. A session outside a
    project can talk but cannot change files; register its project so it is orchestrated.
  - `count_tokens` uses an estimate.
- **Limits:** the node's `Temperature`/`MaxTokens` are ignored. There is no prompt cache across calls, because the
  whole conversation is sent again on each call. Codex and Gemini CLI need a version that supports the flags above
  (a recent one); when a CLI rejects a flag, its error shows in the node test. Antigravity CLI was tested with `agy`
  1.5.2; agy still adds its own environment context, about 2,000 input tokens per call.

Options in `appsettings.json`, sections `AIThread:ClaudeCli`, `AIThread:CodexCli`, `AIThread:GeminiCli` and
`AIThread:AntigravityCli`:

| Key | Default | Meaning |
|---|---|---|
| `Path` | empty | the executable, the npm shim (`.cmd`) or the package's JS file. Empty = PATH → (Claude Code: `%USERPROFILE%\.local\bin`; agy: `%LOCALAPPDATA%\agy\bin`) → npm shim in `%APPDATA%\npm` |
| `MaxProcesses` | `4` | processes of that CLI at once on this machine (all nodes) |
| `BackgroundProcesses` | `1` | how many of `MaxProcesses` background work may hold at once (commit summaries, business wiki, memory, function call scan, skill import). The rest always stay available to threads (planner, executors, tools node) |
| `ClaudeCli:WarmProcesses` | `4` | Claude Code processes started ahead of use, one per model + system prompt, so the next call does not wait for the CLI to start. They stop on their own after 90 unused seconds. `0` = off |
| `ClaudeCli:SettingSources` | `local` | value of `--setting-sources`. Set `user` when the company configuration (e.g. Bedrock) is in user settings |
| `CodexCli:IgnoreUserConfig` | `true` | `--ignore-user-config`. Set `false` when the company provider is in the user's `config.toml` (the `aithread` profile is still skipped) |
| `AntigravityCli:DeleteConversations` | `true` | delete the agy conversation each AIT call made, right after the call |

Detected CLI status: `GET /api/router/cli`.

## Verification

1. **Open a new session** in that CLI — the configuration is only read when a session starts. For Codex run
   `codex --profile aithread`; in oh-my-pi, opencode and Qwen Code choose the AIT model.
2. Type a simple prompt, e.g. "explain the structure of this project".
3. The answer should start with lines like:

   ```
   **AIT** · `MyApp` · thread `5e469b54`
   🧠 Planner · `…`
   ```

4. A new thread shows up in the AIT Dashboard with the log entry `New thread from CLI · MyApp`.

When the answer comes without the `**AIT**` line, see [Troubleshooting](08-troubleshooting.md#the-cli-does-not-go-through-ait).

## Reverting

- UI: the **CLI** menu → turn the same switch off (for Claude Code also through the **AIT** switch in the Project
  table). Only AIT's entries are removed — for Claude Code: `ANTHROPIC_BASE_URL`, `ANTHROPIC_AUTH_TOKEN`,
  `API_TIMEOUT_MS`, the `X-AIThread-Project`/`X-AIThread-Solution` header, and the `permissions.deny` rules AIT added;
  everything else is left alone.
- Manual: remove AIT's entries (the blocks marked `AIThread` in Codex, Gemini CLI and oh-my-pi), or restore from the
  `*.aithread-backup` file.

Open a new CLI session afterwards.

## Notes

- Turning *Orchestration on* off in Setting does not require changing the CLI configuration: the CLI still goes through
  AIT, but its requests are forwarded straight to 9router so the CLI works as a plain agent.
- Threads from all these CLIs show with the source *CLI* in the Dashboard and Telegram.
