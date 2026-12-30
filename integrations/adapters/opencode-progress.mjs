// Both OpenCode v2 hosts use this portable RPC definition. The native composer can submit directly
// to the server, without calling the TUI plugin's JS SDK. Never infer interactivity on the server.
export { delegatedThread, localOrigin } from "./aithread-progress.mjs";
const string = { type: "string" };
const object = properties => ({ type: "object", properties, required: Object.keys(properties), additionalProperties: false });
export const progressRpc = {
  id: "aithread",
  methods: { acknowledge: { input: object({ requestId: string }), output: { type: "boolean" } } },
  events: {
    request: { schema: object({ sessionID: string, inboxID: string, requestId: string, origin: string }) },
    delegated: { schema: object({ sessionID: string, assistantMessageID: string, threadId: string, origin: string }) }
  }
};

export async function progressBridge(ctx) {
  if (!ctx.rpc?.register) return;
  const pending = new Map();
  const rpc = await ctx.rpc.register(progressRpc, {
    async acknowledge({ requestId }) {
      const resolve = pending.get(requestId);
      resolve?.(true);
      return !!resolve;
    }
  });
  return {
    async request(sessionID, inboxID, origin) {
      const requestId = crypto.randomUUID();
      let timer;
      try {
        // Only suppress the proxy's text when a TUI following this exact turn accepted the request.
        const accepted = await new Promise(resolve => {
          pending.set(requestId, resolve);
          timer = setTimeout(() => resolve(false), 300);
          void rpc.events.emit("request", { sessionID, inboxID, requestId, origin }).catch(() => resolve(false));
        });
        if (accepted) return requestId;
      } finally {
        clearTimeout(timer);
        pending.delete(requestId);
      }
    },
    delegated(sessionID, assistantMessageID, thread) {
      return rpc.events.emit("delegated", { sessionID, assistantMessageID, ...thread });
    },
    async dispose() {
      for (const resolve of pending.values()) resolve(false);
      await rpc.dispose();
    }
  };
}
