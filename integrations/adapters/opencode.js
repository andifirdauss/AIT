// OpenCode v1 keeps the prompt/edit gate and text choices; no verified per-turn UI signal.
export const AIThreadGate = async ({ directory }) => ({
  "tool.execute.before": async (input, output) => {
    if (EDIT_TOOLS.has(input.tool)) await guardEdit(directory, input.tool, output.args);
  },
  "experimental.chat.system.transform": async (_input, output) => {
    const answer = await askGate({ hook_event_name: "UserPromptSubmit", cwd: directory });
    if (answer?.additionalContext) output.system.push(answer.additionalContext);
  },
  "chat.headers": async (input, output) => {
    if (input.model.providerID === "aithread") setAitHeaders(output.headers, input.sessionID, directory);
  }
});
