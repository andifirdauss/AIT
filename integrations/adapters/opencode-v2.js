// OpenCode v2 server adapter. The TUI companion marks the user turn, not the shared server process.
import { delegatedThread, localOrigin, progressBridge } from "./opencode-progress.mjs";

const PROVIDER = "aithread";
const AIT_TUI_METADATA = "aithread_native_choice";
const AIT_TOOL_ID = /^toolu_ait_[a-f0-9]{32}$/i;

function choiceMarker(input, answers) {
  const questions = input?.questions;
  const options = questions?.[0]?.options;
  const raw = answers?.[0]?.[0];
  let choice = { cancelled: true };
  if (questions?.length === 1 && options?.length >= 2 && options.length <= 5 &&
      answers?.length === 1 && answers[0]?.length === 1 && typeof raw === "string") {
    const index = options.findIndex(option => option.label === raw);
    const text = raw.trim();
    if (index >= 0) choice = { option: index + 1 };
    else if (text) choice = { text };
  }
  return `AIT_CHOICE_V1:${JSON.stringify(choice)}`;
}

export default {
  id: "aithread",
  async setup(ctx) {
    const turns = new Map();
    const progress = await progressBridge(ctx).catch(() => undefined);
    const directory = ctx.location.directory;
    const addGateContext = async event => {
      const answer = await askGate({ hook_event_name: "UserPromptSubmit", cwd: directory });
      if (answer?.additionalContext) event.system.push({ type: "text", text: answer.additionalContext });
    };

    await ctx.session.hook("context", async event => {
      await addGateContext(event);
      if (event.model.providerID !== PROVIDER) return;
      const user = event.messages.findLast(message => message.role === "user" && message.id !== undefined);
      if (user) turns.set(event.sessionID, { inboxID: user.id, choice: user.metadata?.[AIT_TUI_METADATA] === true });
      else turns.delete(event.sessionID);
    });
    await ctx.session.hook("compaction", addGateContext);
    await ctx.session.hook("generate", addGateContext);
    await ctx.session.hook("title", addGateContext);
    await ctx.session.hook("model.request", async event => {
      const turn = event.kind === "primary" && turns.get(event.sessionID);
      if (turn) turns.delete(event.sessionID);
      const session = await ctx.session.get({ sessionID: event.sessionID }).catch(() => undefined);
      setAitHeaders(event.headers, event.sessionID, session?.location.directory);
      const origin = localOrigin(event.baseURL);
      if (!turn || !session || !origin) return;
      const id = await progress?.request(event.sessionID, turn.inboxID, origin).catch(() => undefined);
      if (id) event.headers["X-AIThread-Progress"] = id;
      // The native composer can bypass the SDK marker. An acknowledgement covers this exact turn.
      if (id || turn.choice) event.headers["X-AIThread-Choice"] = "opencode-v2";
    }, { providerID: PROVIDER });

    await ctx.tool.hook("execute.before", async event => {
      if (EDIT_TOOLS.has(event.tool)) await guardEdit(directory, event.tool, event.input);
    });
    await ctx.tool.hook("execute.after", async event => {
      if (event.status !== "completed") return;
      if (event.tool === "shell" && progress && event.result.output?.exitCode === 0) {
        const id = delegatedThread(event.input?.command, event.result.output.output);
        if (id) await progress.delegated(event.sessionID, event.messageID, id).catch(() => {});
        return;
      }
      if (event.tool !== "question" || !AIT_TOOL_ID.test(event.id)) return;
      const marker = choiceMarker(event.input, event.result.output?.answers);
      event.result.content = [{ type: "text", text: marker }];
    });
    return () => progress?.dispose();
  }
};
