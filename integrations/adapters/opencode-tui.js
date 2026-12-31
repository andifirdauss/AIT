// Loaded only by the OpenCode v2 TUI. Headless clients have a different SDK instance.
import { createSignal } from "solid-js";
import { useTerminalDimensions } from "@opentui/solid";
import { jsx } from "@opentui/solid/jsx-runtime";
import { cliSettings, ProgressMonitor, reportAdapter } from "./aithread-progress.mjs";
import { progressRpc } from "./opencode-progress.mjs";

async function taskNotice() {
  try {
    const settings = cliSettings();
    const response = await fetch(`${settings.origin}/api/my-tasks/count`, {
      proxy: false, redirect: "error", signal: AbortSignal.timeout(500)
    });
    if (!response.ok) return;
    const result = await response.json();
    if (result?.success === true && Number.isSafeInteger(result.data) && result.data > 0) {
      return settings.english ? `My Tasks: ${result.data}` : `Tugas Saya: ${result.data}`;
    }
  } catch {
    // No reminder when the local server or settings are unavailable.
  }
}

function progressView(ctx, rows, history) {
  const size = useTerminalDimensions();
  const [measured, measure] = createSignal(0);
  const body = jsx("box", {
    width: "100%",
    onSizeChange() { measure(this.width); },
    get children() {
      const width = measured() || Math.max(1, size().width - 8);
      const text = ctx.theme.text;
      const tones = { normal: text.base, dim: text.muted, warning: text.feedback.warning.base, error: text.feedback.error.base };
      return rows(width, Math.max(6, Math.floor(size().height / 2))).map(row => jsx("text", {
        wrapMode: "none", flexShrink: 0, fg: tones[row.tone] ?? text.base,
        children: row.tone !== "active" ? row.text : [
          jsx("span", { fg: text.feedback.info.base, children: row.text.slice(0, 1) }), row.text.slice(1)
        ]
      }));
    }
  });
  if (!history) return body;
  return jsx("scrollbox", {
    focused: true,
    get maxHeight() { return Math.max(2, size().height - 6); },
    children: body
  });
}

function installProgress(ctx) {
  const settings = cliSettings();
  const [history, save] = ctx.storage.store("progress", { initial: {} });
  const [revision, invalidate] = createSignal(0);
  const [dialog, setDialog] = createSignal();
  const refresh = () => invalidate(n => n + 1);
  const sessions = new Map();
  const users = new Set();
  const stops = [];
  const on = (type, listener) => stops.push(ctx.data.on(type, listener));
  const current = () => ctx.ui.router.current().sessionID;
  const newMonitor = sessionID => new ProgressMonitor({
    cli: "opencode", settings,
    changed: refresh,
    remember(threadId, origin) {
      void save(draft => { draft[sessionID] = { threadId, origin }; }).catch(() => {});
    }
  });
  const stop = (id, completed) => {
    const turn = sessions.get(id);
    if (!turn) return;
    sessions.delete(id);
    if (completed) turn.monitor.finish();
    else turn.monitor.stop();
  };
  on("session.inbox.enqueued", ({ data }) => {
    if (data.item.type === "user") users.add(data.inboxID);
  });
  on("session.inbox.cancelled", ({ data }) => users.delete(data.inboxID));
  on("session.inbox.delivered", ({ data: { sessionID, inboxID } }) => {
    if (!users.delete(inboxID)) return;
    stop(sessionID, false);
    sessions.set(sessionID, { inboxID, monitor: newMonitor(sessionID) });
  });
  on("session.step.started", ({ data }) => {
    const turn = sessions.get(data.sessionID);
    if (turn) turn.assistantMessageID = data.assistantMessageID;
  });
  for (const end of ["succeeded", "failed", "interrupted"]) {
    on(`session.execution.${end}`, ({ data }) => stop(data.sessionID, end === "succeeded"));
  }
  on("session.deleted", ({ data }) => {
    stop(data.sessionID, false);
    if (history[data.sessionID]) void save(draft => { delete draft[data.sessionID]; }).catch(() => {});
  });

  stops.push(ctx.ui.slot({
    append: "session.composer.top",
    render: input => progressView(ctx, (width, height) => {
      revision();
      if (dialog()?.sessionID === input.sessionID) return [];
      return sessions.get(input.sessionID)?.monitor.rows(width, false, height) ?? [];
    }, false)
  }));
  ctx.keymap.layer(() => ({
    mode: "global",
    commands: [{
      id: "aithread.progress", group: "AIT", palette: true, slash: { name: "progress" },
      title: settings.english ? "Show AIT progress" : "Lihat progres AIT",
      async run() {
        const sessionID = current();
        const monitor = sessions.get(sessionID)?.monitor ?? newMonitor(sessionID);
        const controller = new AbortController();
        const view = { sessionID, controller };
        dialog()?.controller.abort();
        setDialog(view);
        const render = await monitor.history(history[sessionID], controller.signal);
        if (controller.signal.aborted || current() !== sessionID) {
          if (dialog() === view) setDialog(undefined);
          return;
        }
        ctx.ui.dialog.show(() => progressView(ctx, width => {
          revision();
          if (current() !== sessionID) return [];
          const hint = settings.english ? "Esc  Close" : "Esc  Tutup";
          return [...render(width), { text: hint.slice(0, width), tone: "dim" }];
        }, true), () => {
          controller.abort();
          if (dialog() === view) setDialog(undefined);
        });
        ctx.ui.dialog.set({ size: "xlarge" });
      }
    }]
  }));

  // Use the host's existing ordered event feed: step.started/inbox.delivered must precede the
  // corresponding RPC event. A separate events.subscribe stream could race those boundaries.
  if (typeof ctx.client.rpc === "function") {
    const rpc = ctx.client.rpc(progressRpc);
    on(`rpc.${progressRpc.id}.request`, async ({ data, location }) => {
      const turn = sessions.get(data.sessionID);
      if (!turn || turn.inboxID !== data.inboxID || current() !== data.sessionID) return;
      const accepted = await rpc.acknowledge({ requestId: data.requestId }, { location }).catch(() => false);
      if (accepted && sessions.get(data.sessionID) === turn) turn.monitor.request(data.requestId, data.origin);
    });
    on(`rpc.${progressRpc.id}.delegated`, ({ data }) => {
      const turn = sessions.get(data.sessionID);
      if (turn && turn.assistantMessageID === data.assistantMessageID && current() === data.sessionID)
        turn.monitor.follow(data);
    });
  }
  return () => {
    dialog()?.controller.abort();
    for (const off of stops) off();
    for (const id of sessions.keys()) stop(id, false);
  };
}

export default {
  id: "aithread.tui",
  setup(ctx) {
    const cleanup = ctx.ui.slot && ctx.keymap?.layer && ctx.storage?.store && ctx.ui.dialog?.show ? installProgress(ctx) : undefined;
    const session = ctx.client.session;
    const prompt = session.prompt;
    const seen = new Set();
    let active = true;
    const remind = id => {
      if (!id || seen.has(id)) return;
      if (seen.size === 256) seen.delete(seen.values().next().value);
      seen.add(id);
      void taskNotice().then(message => {
        if (active && message) ctx.ui.toast.show({ message, variant: "info" });
      }).catch(() => {});
    };
    // The native composer can bypass the JS SDK; a user inbox admission is also visible in the active TUI.
    const stopInbox = ctx.data.on("session.inbox.enqueued", ({ data }) => {
      const route = ctx.ui.router.current();
      if (data.item.type === "user" && route.type === "session" && route.sessionID === data.sessionID)
        remind(data.inboxID);
    });
    const markPrompt = (input, options) => {
      remind(input.id);
      if (ctx.ui.model.current()?.providerID !== "aithread") return prompt(input, options);
      return prompt({
        ...input,
        metadata: { ...input.metadata, aithread_native_choice: true }
      }, options);
    };
    session.prompt = markPrompt;

    const forms = session.form;
    const cancel = forms.cancel;
    const cancelAitQuestion = (input, options) => {
      const form = ctx.data.session.form.list(input.sessionID)?.find(item => item.id === input.formID);
      if (form?.metadata?.kind !== "question" || !/^toolu_ait_[a-f0-9]{32}$/i.test(form.metadata.tool?.id)) {
        return cancel(input, options);
      }
      // The built-in question's fields are optional. An empty reply completes the same native form with no
      // selection, allowing the server hook to return a cancellation marker instead of ending the CLI turn.
      return forms.reply({ sessionID: input.sessionID, formID: input.formID, answer: {} }, options);
    };
    forms.cancel = cancelAitQuestion;
    reportAdapter("opencode", cliSettings().origin);

    return () => {
      active = false;
      cleanup?.();
      stopInbox();
      if (session.prompt === markPrompt) session.prompt = prompt;
      if (forms.cancel === cancelAitQuestion) forms.cancel = cancel;
    };
  }
};
