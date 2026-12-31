// Shared by the interactive hosts. Nothing here writes to stdout or to a model message.
import { readFileSync } from "node:fs";
import { homedir } from "node:os";
import { join } from "node:path";

const settingsFile = join(process.env.LOCALAPPDATA ?? join(homedir(), "AppData", "Local"), "AIThread", "cli.json");
export function cliSettings() {
  let settings;
  try {
    settings = JSON.parse(readFileSync(settingsFile, "utf8").replace(/^\uFEFF/, ""));
  } catch {
    // First start, or settings being replaced. Use the CLI defaults.
  }
  const port = settings?.Port;
  return {
    english: settings?.Language === "en",
    origin: `http://127.0.0.1:${Number.isInteger(port) && port > 0 && port <= 65535 ? port : 5225}`
  };
}

// A proxy profile can point to a different port than the menu. Never follow a remote host,
// credentials, or arbitrary paths supplied by an adapter, tool response or saved session.
export function localOrigin(url) {
  if (typeof url !== "string" || !/^http:\/\/(?:127\.0\.0\.1|localhost|\[::1\])(?::\d+)?(?:\/|$)/i.test(url)) return;
  if (!URL.canParse(url)) return;
  const parsed = new URL(url);
  if (!parsed.port || Number(parsed.port) > 0) return parsed.origin;
}

const uuid = /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i;
const validId = id => typeof id === "string" && uuid.test(id);
const terminal = new Set(["Completed", "Failed", "Cancelled", "RolledBack", "AwaitingInput"]);

// Match the actual executable and its arguments, not examples embedded in a prompt. Handle the
// skill's bash heredoc, PowerShell here-string and cmd.exe input redirection without running a shell.
export function delegatedThread(command, output) {
  if (typeof command !== "string" || typeof output !== "string") return;
  let invocation = command.trim().replace(/\r\n/g, "\n");
  const here = invocation.match(/^(?:\$OutputEncoding\s*=\s*\[System\.Text\.UTF8Encoding\]::new\(\$false\)\n)?@'\n[\s\S]*?\n'@\s*\|\s*([^\n]+)$/i);
  if (here) invocation = here[1];
  const heredoc = invocation.match(/^([^\n<>]+?)\s*<<\s*(['"]?)(\w+)\2\s*\n[\s\S]*\n\3$/);
  if (heredoc) invocation = heredoc[1];
  invocation = invocation.replace(/\s+<\s*(?:"[^"\n]+"|[^\s;&|<>]+)$/, "");
  if (!/^aithread(?:\.exe|\.cmd)?\s/i.test(invocation)) return;
  const tokens = invocation.match(/(?:"[^"\n]*"|'[^'\n]*'|[^\s'";&|<>`]+)|\S/g);
  if (tokens.some(token => /^[;&|<>`'"]$/.test(token)) || /[\n\r]/.test(invocation)) return;
  const args = tokens.slice(1).map(arg => arg.toLowerCase());
  if (!args.includes("--json")) return;
  if (args[0] === "chat") {
    if (!args.includes("--detach") || !args.includes("-p")) return;
  } else if (args.length !== 5 || args[0] !== "thread" || args[1] !== "approve" || !validId(args[2]) ||
      !["once", "always", "deny", "wait", "tunggu", "independent", "lain", "branch", "cabang"].includes(args[3])) return;
  try {
    // Both hosts can merge stderr (repository notices) with stdout. AgentOutput writes one
    // complete JSON line. Never bind a thread from an arbitrary snippet or ambiguous output.
    const documents = output.split(/\r?\n/).filter(line => line.trimStart().startsWith("{"));
    if (documents.length !== 1) return;
    const result = JSON.parse(documents[0]);
    if (!validId(result?.threadId) || (args[0] === "thread" && !result.continues)) return;
    const origin = localOrigin(result.url);
    if (origin && new URL(result.url).pathname.toLowerCase() === `/thread/detail/${result.threadId.toLowerCase()}`)
      return { threadId: result.threadId, origin };
  } catch {
    // A truncated or failed shell command is not confirmation of a thread.
  }
}

function duration(ms) {
  const seconds = Math.max(0, Math.floor(ms / 1000));
  if (seconds < 60) return `${seconds}s`;
  const two = n => String(n % 60).padStart(2, "0");
  const minutes = Math.floor(seconds / 60);
  return (minutes < 60 ? `${minutes}m` : `${Math.floor(minutes / 60)}h${two(minutes)}m`) + `${two(seconds)}s`;
}

const clean = text => String(text ?? "").replace(/[\p{Cc}\p{Cf}\u2028\u2029]/gu, "");
function cells(char) {
  if (/\p{Mark}/u.test(char)) return 0;
  return /[\u1100-\u115f\u2e80-\ua4cf\uac00-\ud7a3\uf900-\ufaff\uff01-\uff60\u{1f000}-\u{10ffff}]/u.test(char) ? 2 : 1;
}
function columns(text) {
  let n = 0;
  for (const char of text) n += cells(char);
  return n;
}
function fit(text, width) {
  if (width < 1) return "";
  if (columns(text) <= width) return text;
  const chars = Array.from(text);
  let left = "", right = "", room = width - 1;
  for (const char of chars) {
    if (room - cells(char) < Math.floor(width / 2)) break;
    left += char;
    room -= cells(char);
  }
  for (let i = chars.length - 1; i >= 0 && cells(chars[i]) <= room; i--) {
    right = chars[i] + right;
    room -= cells(chars[i]);
  }
  return left + "…" + right;
}

function timeline(tasks, width, now) {
  const visible = tasks.filter(t => t.startedAt);
  if (!visible.length || width < 1) return [];
  const end = t => t.completedAt ? Date.parse(t.completedAt) : t.status === "Running" ? now : Date.parse(t.startedAt);
  const first = Math.min(...visible.map(t => Date.parse(t.startedAt)));
  const last = Math.max(...visible.map(end));
  const keyWidth = Math.min(Math.max(...visible.map(t => columns(clean(t.key)))), Math.max(1, Math.floor(width / 4)));
  const bars = Math.max(0, Math.min(width - keyWidth - 20, 24, Math.floor(width / 3)));
  const scale = bars / Math.max(1, last - first);
  const paths = visible.map(t => clean(t.file).replaceAll("\\", "/"));
  const suffixes = new Map();
  for (const path of new Set(paths.map(p => p.toLowerCase()))) {
    for (let i = 0; i >= 0;) {
      const suffix = path.slice(i);
      suffixes.set(suffix, (suffixes.get(suffix) ?? 0) + 1);
      const slash = path.indexOf("/", i);
      i = slash < 0 ? -1 : slash + 1;
    }
  }
  return visible.map((task, i) => {
    const key = fit(clean(task.key), keyWidth);
    let line = key + " ".repeat(keyWidth - columns(key));
    if (bars) {
      const start = Math.min(bars - 1, Math.floor((Date.parse(task.startedAt) - first) * scale));
      const stop = Math.min(bars, Math.max(start + 1, Math.ceil((end(task) - first) * scale)));
      line += "  " + (" ".repeat(start) + "─".repeat(stop - start)).padEnd(bars) + "  ";
    } else line += " ";
    const path = paths[i];
    let pos = path.lastIndexOf("/");
    while (pos >= 0 && suffixes.get(path.slice(pos + 1).toLowerCase()) > 1)
      pos = pos === 0 ? -1 : path.lastIndexOf("/", pos - 1);
    line += fit(path.slice(pos + 1), width - keyWidth - (bars ? bars + 4 : 1));
    return { text: "   " + line.trimEnd(), tone: task.status === "Running" ? "normal" : "dim", task: true };
  });
}

// Each row has a semantic tone. Only the terminal host applies styles, never the transcript.
export function progressRows(p, width, { english = false, now = Date.now(), history = false, offlineAt, startedAt, observedAt, height, proxy = false, shown = false } = {}) {
  const t = (id, en) => english ? en : id;
  const done = terminal.has(p.status), waiting = p.status === "AwaitingInput";
  if (!history && (!p.enabled || (done && !waiting))) return [];
  const rows = [];
  const add = (text, tone = "dim") => rows.push({ text: fit(clean(text), width), tone });
  const performance = history && done ? p.performance : undefined;
  const detailRow = (text, tone = "dim") => {
    const space = Math.max(1, width - 3);
    let prefix = tone === "warning" ? "!  " : "   ";
    while (text.length > space) {
      const split = text.lastIndexOf(" ", space);
      if (split <= 0) break;
      add(prefix + text.slice(0, split), tone);
      prefix = "   ";
      text = text.slice(split + 1);
    }
    add(prefix + text, tone);
  };
  const project = clean(p.project);
  if (history || !proxy) add(["AIT", project && fit(project, Math.max(1, width - 17)), p.threadId.slice(0, 8)].filter(Boolean).join(" · "), "normal");
  const activity = p.activity;
  const elapsed = now - (startedAt ?? Date.parse(p.createdAt));
  if (!history && !shown && !waiting && !activity?.urgent && !offlineAt && elapsed < 2000) return rows;
  const clock = offlineAt ?? now;
  const normalTasks = p.tasks.filter(task => !task.fix);
  const success = normalTasks.filter(task => task.status === "Succeeded").length;
  const parallel = p.status === "Planning" && normalTasks.some(task => task.startedAt);
  const count = p.plannedTasks;
  const rounds = p.fixRounds > 0 ? `${t("Putaran perbaikan", "Fix rounds")}: ${p.fixRounds}` : "";
  const stages = [
    ["Pending", t("Antrean", "Queue")],
    ["Planning", "Planner", p.planningMs, count > 0 && `${count} ${t("tugas", count === 1 ? "task" : "tasks")}`],
    ["Executing", t("Eksekusi", "Execution"), p.executionMs, count > 0 && `${success}/${count} ${t("berhasil", "succeeded")}`],
    ["Verifying", t("Verifikasi", "Verification"), p.verificationMs, [p.verification, rounds].filter(Boolean).join(" · ")],
    ["Testing", t("Pengujian", "Testing"), p.testingMs, p.testing],
    ["Wrapping", t("Jawaban", "Answer"), p.wrappingMs]
  ];
  const current = stages.findIndex(stage => stage[0] === p.status);
  for (const [i, [status, name, ms, summary]] of stages.entries()) {
    const active = i === current;
    const known = ms != null || (status === "Executing" && normalTasks.some(task => task.startedAt)) ||
      (status === "Verifying" || status === "Testing") && summary;
    if (active || (known && (done || i < current))) {
      const stageMs = active ? activity?.stageStartedAt && clock - Date.parse(activity.stageStartedAt) : ms;
      const timing = stageMs != null ? duration(stageMs) : active && observedAt != null && `${t("dipantau", "observed")} ${duration(clock - observedAt)}`;
      const action = active && !(status === "Executing" && summary && !activity?.urgent) ? activity?.text : summary;
      const failed = status === "Executing" && normalTasks.some(task => task.status === "Failed");
      const completed = failed ? "✗" : ["Planning", "Executing"].includes(status) && (!done || p.status === "Completed") ? "✓" : "·";
      const indicator = active ? (offlineAt ? "?" : activity?.urgent ? "!" : "⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏"[Math.floor(now / 1000) % 10]) : completed;
      const line = [action, timing].filter(Boolean).join(" · ");
      add(`${indicator}  ${line ? name.padEnd(width >= 50 ? 13 : name.length + 1) + line : name}`,
        !active ? "dim" : offlineAt || activity?.urgent ? "warning" : "active");
      if (performance) {
        for (const metric of performance.metrics) {
          if (metric.stage !== status) continue;
          const time = metric.ms == null ? "" : " · " + (metric.ms < 1000 ? `${metric.ms}ms` : duration(metric.ms));
          detailRow(metric.label + time);
        }
      }
      if (active && !offlineAt && (history || activity?.urgent || elapsed >= 5000)) {
        let detail = activity?.detail;
        let last = activity?.at ? Date.parse(activity.at) : observedAt ?? Date.parse(p.createdAt);
        for (const task of p.tasks) {
          const at = task.completedAt || task.startedAt;
          if (at) last = Math.max(last, Date.parse(at));
        }
        if (parallel && !activity?.urgent) {
          const running = normalTasks.filter(task => task.status === "Running").length;
          detail = `${t("Eksekusi paralel", "Parallel execution")} · ${running} ${t("berjalan", "running")} · ${success} ${t("berhasil", "succeeded")}`;
        } else if (status === "Verifying" && !detail) detail = rounds;
        const idle = clock - last;
        if (!activity?.urgent && idle >= 30000) detail = `${t("Aktivitas terakhir", "Last activity")} ${duration(idle)} ${t("lalu", "ago")} · ${detail || activity?.text || name}`;
        if (detail) add(`   ${detail}`);
      }
    }
    if (status === "Executing") rows.push(...timeline(normalTasks, width - 3, clock));
  }
  if (offlineAt) add(t("Pemantau terputus · status terakhir", "Monitor disconnected · last known status"), "warning");
  if (done) {
    const status = { Completed: t("Selesai", "Completed"), Failed: t("Gagal", "Failed"), Cancelled: t("Dibatalkan", "Cancelled"),
      RolledBack: t("Dikembalikan", "Rolled back"), AwaitingInput: activity?.text || t("Menunggu jawaban", "Waiting for input") }[p.status];
    if (performance) for (const note of performance.notes) detailRow(note);
    if (history && p.restoreWarnings?.length) {
      detailRow(p.restoreWarnings[0], "warning");
      for (let i = 1; i < p.restoreWarnings.length; i++) detailRow(p.restoreWarnings[i]);
    }
    const total = p.completedAt && p.createdAt ? Date.parse(p.completedAt) - Date.parse(p.createdAt) : p.totalMs;
    if (performance && p.totalMs != null && duration(p.totalMs) !== duration(total))
      detailRow(`${t("Waktu aktif", "Active time")} · ${duration(p.totalMs)}`);
    add([status, total != null && duration(total)].filter(Boolean).join(" · "), waiting ? "warning" : p.status === "Failed" ? "error" : "normal");
    if (waiting && activity?.detail) add(`   ${activity.detail}`, "warning");
  } else if (history && p.createdAt) add(`${t("Berjalan", "Running")} · ${duration(clock - Date.parse(p.createdAt))}`);
  if (!history && rows.length > height) {
    const first = rows.findIndex(row => row.task);
    const n = rows.filter(row => row.task).length;
    if (n) {
      const missing = Math.min(n, rows.length - height + 1);
      rows.splice(first, missing, { text: fit(`   +${missing} · /progress`, width), tone: "dim" });
    }
  }
  return rows;
}

async function json(url, signal) {
  const response = await fetch(url, { proxy: false, redirect: "error", signal: AbortSignal.any([signal, AbortSignal.timeout(2000)]) });
  if (!response.ok) throw new Error("Progress unavailable");
  const result = await response.json();
  if (!result.success) throw new Error("Progress unavailable");
  return result.data;
}

// Diagnostik bersifat opsional. Hanya tanda terima dari aliran lokal yang membuktikan koneksi.
export function reportAdapter(cli, origin, evidence) {
  if (!origin || localOrigin(origin) !== origin) return;
  void fetch(`${origin}/api/progress/adapters`, {
    method: "POST", proxy: false, redirect: "error", signal: AbortSignal.timeout(2000),
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ cli, pid: globalThis.process?.pid, ...evidence })
  }).then(response => response.body?.cancel()).catch(() => {});
}

async function stream(url, signal, accept, cli) {
  const timeout = new AbortController();
  let watchdog;
  const arm = () => {
    clearTimeout(watchdog);
    watchdog = setTimeout(() => timeout.abort(), 35000);
  };
  arm();
  try {
    const headers = { Accept: "text/event-stream" };
    if (cli) headers["X-AIThread-Adapter"] = cli;
    const response = await fetch(url, { proxy: false, redirect: "error", headers,
      signal: AbortSignal.any([signal, timeout.signal]) });
    if (!response.ok || !response.body) throw new Error("Progress stream unavailable");
    const decoder = new TextDecoder();
    let pending = "";
    for await (const chunk of response.body) {
      arm();
      pending += decoder.decode(chunk, { stream: true });
      const frames = pending.split(/\r?\n\r?\n/);
      pending = frames.pop();
      for (const frame of frames) {
        if (!/^event: *progress\r?$/m.test(frame)) continue;
        const data = frame.split(/\r?\n/).filter(line => line.startsWith("data:")).map(line => line.slice(5)).join("\n");
        const receipt = cli && /^id: *([a-f\d-]{36})\r?$/im.exec(frame)?.[1];
        if (!accept(JSON.parse(data), receipt)) return;
      }
    }
  } finally {
    clearTimeout(watchdog);
  }
}

function pause(ms, signal) {
  return new Promise(resolve => {
    const id = setTimeout(finish, ms);
    function finish() {
      clearTimeout(id);
      signal.removeEventListener("abort", finish);
      resolve();
    }
    signal.addEventListener("abort", finish, { once: true });
  });
}

// One controller per CLI session. The request lookup and stream share the same lifetime. A turn
// replacement aborts both and invalidates any late promise, even when the server resumes the same id.
export class ProgressMonitor {
  constructor({ settings = cliSettings(), remember, changed, cli }) {
    this.settings = settings;
    this.cli = cli;
    this.remember = remember;
    this.changed = changed;
  }

  get visible() {
    return !!this.snapshot?.enabled && (!terminal.has(this.snapshot.status) || this.snapshot.status === "AwaitingInput");
  }

  rows(width, history = false, height) {
    if (!this.snapshot) return [];
    return progressRows(this.snapshot, width, { history, height, english: this.settings.english,
      now: this.now, offlineAt: this.offlineAt, startedAt: this.startedAt, observedAt: this.observedAt,
      proxy: !!this.requestId, shown: this.shown });
  }

  stop() {
    this.controller?.abort();
    clearTimeout(this.timer);
    this.controller = this.timer = this.offlineAt = this.requestId = this.threadId = this.snapshot = this.historyEnd = undefined;
    this.shown = false;
    this.changed();
  }

  finish() {
    // A short response can beat the first lookup. Keep only a cancellable, one-shot history lookup.
    const pending = !this.threadId && this.requestId;
    this.stop();
    if (!pending) return;
    this.controller = new AbortController();
    const signal = this.controller.signal;
    void json(`${this.origin}/api/progress/requests/${pending}`, signal).then(id => {
      if (!signal.aborted && validId(id)) this.remember(id, this.origin);
    }).catch(() => {});
  }

  request(id, url) {
    const origin = localOrigin(url);
    if (validId(id) && origin) this.start(origin, undefined, id);
  }

  follow({ threadId, origin }) {
    if (validId(threadId) && origin && localOrigin(origin) === origin) this.start(origin, threadId);
  }

  start(origin, threadId, requestId) {
    this.stop();
    this.origin = origin;
    this.requestId = requestId;
    this.startedAt = requestId ? Date.now() : undefined;
    this.controller = new AbortController();
    const signal = this.controller.signal;
    void this.watch(threadId, requestId, signal).catch(() => {
      if (!signal.aborted) this.stop();
    });
  }

  update(force = false) {
    clearTimeout(this.timer);
    const wait = this.now + 500 - Date.now();
    if (!force && wait > 0) {
      this.timer = setTimeout(() => this.update(), wait);
      return;
    }
    this.now = Date.now();
    const p = this.snapshot;
    if (p && !terminal.has(p.status) && !this.offlineAt) {
      const elapsed = this.now - (this.startedAt ?? Date.parse(p.createdAt));
      if (elapsed >= 2000 || p.activity?.urgent) this.shown = true;
      const next = 1000 - (elapsed % 1000);
      const deadline = elapsed < 2000 ? 2000 : 5000;
      this.timer = setTimeout(() => this.update(elapsed < deadline && elapsed + next >= deadline), next);
    }
    this.changed();
  }

  async watch(id, requestId, signal) {
    const api = this.origin + "/api";
    let delay = 120;
    while (!signal.aborted && !id) {
      try {
        id = await json(`${api}/progress/requests/${requestId}`, signal);
      } catch {
        if (signal.aborted) return;
      }
      if (signal.aborted) return;
      if (!id) {
        await pause(delay, signal);
        delay = Math.min(1500, delay * 2);
      }
    }
    if (signal.aborted || !validId(id)) return;
    this.threadId = id;
    this.remember(id, this.origin);
    const url = `${api}/threads/${id}/progress`;
    const accept = (p, receipt) => {
      if (signal.aborted || p?.threadId !== id || !Array.isArray(p.tasks)) return false;
      if (this.cli && validId(receipt)) reportAdapter(this.cli, this.origin, { threadId: id, requestId, receipt });
      const changedStage = this.snapshot?.status !== p.status;
      if (changedStage) this.observedAt = Date.now();
      const force = this.offlineAt || changedStage || p.activity?.urgent || this.snapshot?.enabled !== p.enabled;
      this.snapshot = p;
      this.offlineAt = undefined;
      if (terminal.has(p.status)) this.historyEnd?.(p);
      this.update(force);
      return !terminal.has(p.status);
    };
    delay = 500;
    while (!signal.aborted) {
      try {
        await stream(`${url}/stream`, signal, accept, this.cli);
      } catch {
        // A broken SSE connection is not a failed thread. Resync with an independent snapshot.
      }
      if (signal.aborted || terminal.has(this.snapshot?.status)) return;
      if (!this.offlineAt) {
        this.offlineAt = Date.now();
        this.update(true);
      }
      await pause(delay, signal);
      if (signal.aborted) return;
      try {
        if (!accept(await json(url, signal))) return;
      } catch {
        if (signal.aborted) return;
      }
      delay = Math.min(5000, delay * 2);
    }
  }

  // Opening history never creates a second stream, restarts a task or changes the panel clock.
  async history(last, signal) {
    const id = this.threadId ?? last?.threadId;
    const origin = this.threadId ? this.origin : localOrigin(last?.origin);
    const en = this.settings.english;
    const message = text => width => [{ text: fit(text, width), tone: "dim" }];
    if (!validId(id) || !origin) return message(en ? "No AIT thread in this session." : "Belum ada thread AIT di sesi ini.");
    const current = () => this.snapshot?.threadId === id && this.origin === origin;
    let p = current() ? this.snapshot : undefined;
    const url = `${origin}/api/threads/${id}/progress?history=true&language=${en ? "en" : "id"}`;
    const valid = snapshot => snapshot?.threadId === id && Array.isArray(snapshot.tasks);
    const sameRun = (a, b) => a.status === b.status && a.completedAt === b.completedAt && a.createdAt === b.createdAt;
    const load = async () => {
      try {
        const saved = await json(url, signal);
        if (!signal.aborted && valid(saved) && (!p || sameRun(saved, p))) p = saved;
      } catch {
        // The existing snapshot remains useful without the optional history breakdown.
        if (!p && current()) p = this.snapshot;
      }
    };
    if (!p || terminal.has(p.status)) await load();
    if (!valid(p)) return message(en ? "AIT progress unavailable." : "Progres AIT tidak tersedia.");
    if (current() && !terminal.has(this.snapshot.status) && !signal.aborted) {
      // The open overlay shares this stream's terminal event. Rendering/resizing never starts a request.
      const finish = snapshot => {
        this.historyEnd = undefined;
        p = snapshot;
        void load().then(() => { if (!signal.aborted) this.changed(); });
      };
      this.historyEnd = finish;
      signal.addEventListener("abort", () => { if (this.historyEnd === finish) this.historyEnd = undefined; }, { once: true });
    }
    return width => {
      if (current() && !terminal.has(this.snapshot.status)) {
        p = this.snapshot;
        return this.rows(width, true);
      }
      return progressRows(p, width, { history: true, english: en });
    };
  }
}
