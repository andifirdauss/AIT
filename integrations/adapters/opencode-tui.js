// Loaded only by the OpenCode v2 TUI. Headless clients have a different SDK instance.
export default {
  id: "aithread.tui",
  setup(ctx) {
    const session = ctx.client.session;
    const prompt = session.prompt;
    const markPrompt = (input, options) => {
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
      if (session.prompt === markPrompt) session.prompt = prompt;
      if (forms.cancel === cancelAitQuestion) forms.cancel = cancel;
    };
  }
};
