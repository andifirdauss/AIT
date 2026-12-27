// OpenCode v2 server adapter. The TUI companion marks the user turn, not the shared server process.
const PROVIDER = "aithread";
const AIT_TUI_METADATA = "aithread_native_choice";
const AIT_TOOL_ID = /^toolu_ait_[a-f0-9]{32}$/i;

function choiceMarker(input, answers) {
  const questions = input?.questions;
  const options = questions?.[0]?.options;
  const raw = answers?.[0]?.[0];
  let choice = { cancelled: true };
  if (questions?.length === 1 && options?.length >= 2 && options.length <= 4 &&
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
    const interactive = new Set();
    const directory = ctx.location.directory;
    const addGateContext = async event => {
      const answer = await askGate({ hook_event_name: "UserPromptSubmit", cwd: directory });
      if (answer?.additionalContext) event.system.push({ type: "text", text: answer.additionalContext });
    };

    await ctx.session.hook("context", async event => {
      await addGateContext(event);
      if (event.model.providerID !== PROVIDER) return;
      const user = event.messages.findLast(message => message.role === "user" && message.id !== undefined);
      if (user?.metadata?.[AIT_TUI_METADATA] === true) interactive.add(event.sessionID);
      else interactive.delete(event.sessionID);
    });
    await ctx.session.hook("compaction", addGateContext);
    await ctx.session.hook("generate", addGateContext);
    await ctx.session.hook("title", addGateContext);
    await ctx.session.hook("model.request", async event => {
      const canChoose = event.kind === "primary" && interactive.delete(event.sessionID);
      const session = await ctx.session.get({ sessionID: event.sessionID }).catch(() => undefined);
      setAitHeaders(event.headers, event.sessionID, session?.location.directory);
      if (session && canChoose) event.headers["X-AIThread-Choice"] = "opencode-v1";
    }, { providerID: PROVIDER });

    await ctx.tool.hook("execute.before", async event => {
      if (EDIT_TOOLS.has(event.tool)) await guardEdit(directory, event.tool, event.input);
    });
    await ctx.tool.hook("execute.after", event => {
      if (event.tool !== "question" || !AIT_TOOL_ID.test(event.id) || event.status !== "completed") return;
      const marker = choiceMarker(event.input, event.result.output?.answers);
      event.result.content = [{ type: "text", text: marker }];
    });
  }
};
