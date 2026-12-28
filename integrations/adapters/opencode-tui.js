// Loaded only by the OpenCode v2 TUI. Headless clients have a different SDK instance.
import { readFile } from "node:fs/promises";
import { homedir } from "node:os";
import { join } from "node:path";

const cliSettings = join(process.env.LOCALAPPDATA ?? join(homedir(), "AppData", "Local"), "AIThread", "cli.json");

async function taskNotice() {
  try {
    const settings = await readFile(cliSettings, "utf8").then(text => JSON.parse(text.replace(/^\uFEFF/, "")), () => null);
    const configured = settings?.Port;
    const port = Number.isInteger(configured) && configured > 0 && configured <= 65535 ? configured : 5225;
    const response = await fetch(`http://127.0.0.1:${port}/api/my-tasks/count`, {
      proxy: false, redirect: "error", signal: AbortSignal.timeout(500)
    });
    if (!response.ok) return;
    const result = await response.json();
    if (result?.success === true && Number.isSafeInteger(result.data) && result.data > 0) {
      return settings?.Language === "en" ? `My Tasks: ${result.data}` : `Tugas Saya: ${result.data}`;
    }
  } catch {
    // No reminder when the local server or settings are unavailable.
  }
}

export default {
  id: "aithread.tui",
  setup(ctx) {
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

    return () => {
      active = false;
      stopInbox();
      if (session.prompt === markPrompt) session.prompt = prompt;
      if (forms.cancel === cancelAitQuestion) forms.cancel = cancel;
    };
  }
};
