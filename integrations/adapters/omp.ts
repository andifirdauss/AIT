// AIT for oh-my-pi: retains the prompt/edit gate and answers AIT questions in the TUI.
import { spawn } from "node:child_process";
import { cliSettings, delegatedThread, localOrigin, ProgressMonitor, reportAdapter } from "./aithread-progress.mjs";
import type { ExtensionAPI, ExtensionContext } from "@oh-my-pi/pi-coding-agent";
import { Type } from "typebox";

const GATE = "__AIT_GATE__";
const EDIT_TOOLS = { edit: true, write: true, ast_edit: true, notebook: true };
const SELECT_TOOL = "ait_select";
const AIT_TOOL_ID = /^toolu_ait_[a-f0-9]{32}$/i;
const parameters = Type.Object({
	question: Type.String(),
	options: Type.Array(Type.Object({ label: Type.String(), description: Type.Optional(Type.String()) }), { minItems: 2, maxItems: 5 }),
	approval: Type.Optional(Type.Boolean()),
	language: Type.String()
});

type Choice = { option: number } | { text: string } | { cancelled: true };
const cancelled = { cancelled: true } as const;
const choiceResult = (choice: Choice) => ({
	content: [{ type: "text" as const, text: `AIT_CHOICE_V1:${JSON.stringify(choice)}` }],
	details: choice
});

function isInteractiveAit(ctx: ExtensionContext): boolean {
	return ctx.mode === "tui" && ctx.hasUI && ctx.model?.provider === "AIT" && ctx.model.api === "anthropic-messages";
}

const PROGRESS = "aithread-progress";

function interactive(ctx: ExtensionContext) {
	return ctx.mode === "tui" && ctx.hasUI && ctx.agent?.kind !== "sub";
}

function styled(theme: ExtensionContext["ui"]["theme"], rows: { text: string; tone: string }[]) {
	return rows.map(({ text, tone }) => {
		if (tone === "active") return theme.fg("accent", text.slice(0, 1)) + text.slice(1);
		if (tone === "warning" || tone === "error" || tone === "dim") return theme.fg(tone, text);
		return text;
	});
}

interface ProgressSession {
	sessionId: string;
	monitor: ProgressMonitor;
	dispose(): void;
	history(): Promise<void>;
}

function progressSession(pi: ExtensionAPI, ctx: ExtensionContext): ProgressSession {
	const sessionId = ctx.sessionManager.getSessionId();
	const settings = cliSettings();
	let widget = false;
	let redraw: (() => void) | undefined;
	let overlay: (() => void) | undefined;
	let dialog: AbortController | undefined;
	const monitor = new ProgressMonitor({
		cli: "omp", settings,
		remember(threadId: string, origin: string) {
			if (ctx.sessionManager.getSessionId() === sessionId) pi.appendEntry(PROGRESS, { sessionId, threadId, origin });
		},
		changed() {
			overlay?.();
			const visible = monitor.visible && !dialog;
			if (widget === visible) return redraw?.();
			widget = visible;
			if (!visible) {
				redraw = undefined;
				ctx.ui.setWidget(PROGRESS, undefined);
				return;
			}
			ctx.ui.setWidget(PROGRESS, (ui, theme) => {
				redraw = () => ui.requestRender();
				return { render: width => styled(theme, monitor.rows(width, false, Math.max(6, Math.floor(ui.size().rows / 2)))) };
			});
		}
	});
	return {
		sessionId, monitor,
		dispose() { dialog?.abort(); monitor.stop(); },
		async history() {
			if (dialog) return;
			const branch = ctx.sessionManager.getBranch();
			let last: unknown;
			for (let i = branch.length - 1; i >= 0; i--) {
				const item = branch[i];
				if (item.type !== "custom" || item.customType !== PROGRESS) continue;
				const data = item.data;
				if (data && typeof data === "object" && "sessionId" in data && data.sessionId === sessionId &&
					"threadId" in data && typeof data.threadId === "string") {
					last = data;
					break;
				}
			}
			const controller = new AbortController();
			dialog = controller;
			try {
				const renderRows = await monitor.history(last, controller.signal);
				if (controller.signal.aborted) return;
				monitor.changed();
				await ctx.ui.custom<void>((ui, theme, _keys, done) => {
					let offset = 0;
					overlay = () => ui.requestRender();
					return {
						render(width) {
							const rows = styled(theme, renderRows(width));
							const limit = Math.max(1, ui.size().rows - 4);
							offset = Math.max(0, Math.min(offset, rows.length - limit));
							const hint = settings.english ? "Esc  Close" : "Esc  Tutup";
							return [...rows.slice(offset, offset + limit), theme.fg("dim", (hint + (rows.length > limit ? "  ↑ ↓" : "")).slice(0, width))];
						},
						handleInput(data) {
							if (data === "\x1b" || data === "\x1b[27u" || data === "q") return done();
							if (data === "\x1b[A" || data === "k") offset--;
							if (data === "\x1b[B" || data === "j") offset++;
							ui.requestRender();
						}
					};
				}, { overlay: true, signal: controller.signal });
			} catch (error) {
				if (!controller.signal.aborted) throw error;
			} finally {
				dialog = overlay = undefined;
				if (!controller.signal.aborted) {
					controller.abort();
					monitor.changed();
				}
			}
		}
	};
}

async function remindMyTasks(ctx: ExtensionContext): Promise<void> {
	try {
		const settings = cliSettings();
		const options = { proxy: false, redirect: "error" as const, signal: AbortSignal.timeout(500) };
		const response = await fetch(`${settings.origin}/api/my-tasks/count`, options);
		if (!response.ok) return;
		const result = await response.json();
		if (result?.success === true && Number.isSafeInteger(result.data) && result.data > 0) {
			ctx.ui.notify(settings.english ? `My Tasks: ${result.data}` : `Tugas Saya: ${result.data}`, "info");
		}
	} catch {
		// The reminder is optional and never changes the input or starts AIT.
	}
}

type GateAnswer = { additionalContext?: string; permissionDecision?: string; permissionDecisionReason?: string };

// The gate's answer, or null. A throwing handler would block the tool, so nothing may escape from here.
function askGate(payload: unknown): Promise<GateAnswer | null> {
	return new Promise(resolve => {
		try {
			const child = spawn("node", [GATE], { stdio: ["pipe", "pipe", "ignore"], windowsHide: true });
			const timer = setTimeout(() => child.kill(), 3000);
			let output = "";
			child.stdout.on("data", chunk => (output += chunk));
			child.on("error", () => resolve(null));
			child.on("close", () => {
				clearTimeout(timer);
				try {
					const result: { hookSpecificOutput?: GateAnswer } = JSON.parse(output);
					resolve(result.hookSpecificOutput ?? null);
				} catch {
					resolve(null);
				}
			});
			child.stdin.on("error", () => {});
			child.stdin.end(JSON.stringify(payload));
		} catch {
			resolve(null);
		}
	});
}

export default function (pi: ExtensionAPI): void {
	let session: ProgressSession | undefined;
	let running = false;
	const shells = new Set<string>();
	const reset = () => {
		running = false;
		shells.clear();
		session?.dispose();
		session = undefined;
	};
	const current = (ctx: ExtensionContext) => {
		if (session && session.sessionId !== ctx.sessionManager.getSessionId()) reset();
		return session ??= progressSession(pi, ctx);
	};
	pi.on("session_start", (_event, ctx) => {
		if (interactive(ctx)) reportAdapter("omp", cliSettings().origin);
	});
	pi.on("session_switch", reset);
	pi.on("session_clear", reset);
	pi.on("session_shutdown", reset);
	pi.on("agent_start", (_event, ctx) => {
		if (!interactive(ctx)) return;
		current(ctx).monitor.stop();
		running = true;
		shells.clear();
	});
	pi.on("agent_end", (_event, ctx) => {
		if (!interactive(ctx) || session?.sessionId !== ctx.sessionManager.getSessionId()) return;
		running = false;
		shells.clear();
		session?.monitor.finish();
	});
	pi.registerCommand("progress", {
		description: cliSettings().english ? "Show AIT progress for this session" : "Lihat progres AIT untuk sesi ini",
		async handler(_args, ctx) {
			if (interactive(ctx)) await current(ctx).history();
		}
	});
	pi.on("tool_result", (event, ctx) => {
		if (event.toolName !== "bash" || !interactive(ctx) || !running || session?.sessionId !== ctx.sessionManager.getSessionId() ||
			!shells.delete(event.toolCallId) || event.isError) return;
		const text = event.content[0];
		if (text?.type !== "text") return;
		const thread = delegatedThread(event.input.command, text.text);
		if (thread) session?.monitor.follow(thread);
	});
	pi.registerTool({
		name: SELECT_TOOL,
		label: "AIT",
		description: "Display a single-choice question from AIT.",
		parameters,
		approval: "read",
		loadMode: "essential",
		async execute(toolCallId, args, signal, _onUpdate, ctx) {
			if (!isInteractiveAit(ctx) || !AIT_TOOL_ID.test(toolCallId) || ctx.toolContext?.hasUI === false || signal?.aborted)
				return choiceResult(cancelled);

			const english = args.language === "en";
			const other = english ? "Other (type an answer)" : "Lainnya (ketik jawaban)";
			const options = args.options.map((option, index) => ({ ...option, label: `${index + 1}. ${option.label}` }));
			if (!args.approval) options.push({ label: other });
			const selected = await ctx.ui.select(args.question, options, { signal });
			if (signal?.aborted) return choiceResult(cancelled);
			if (!args.approval && selected === other) {
				const text = (await ctx.ui.input(english ? "Your answer" : "Jawaban Anda", undefined, { signal }))?.trim();
				return choiceResult(text && !signal?.aborted ? { text } : cancelled);
			}
			const index = options.findIndex(option => option.label === selected);
			return choiceResult(index < 0 ? cancelled : { option: index + 1 });
		}
	});

	pi.on("before_provider_request", ({ payload }, ctx) => {
		if (!isInteractiveAit(ctx) || !payload || typeof payload !== "object" || !("messages" in payload)) return;
		const metadata = "metadata" in payload && payload.metadata && typeof payload.metadata === "object" ? payload.metadata : {};
		const next = { ...metadata, aithread_choice: "omp-v2" };
		if (!running || !interactive(ctx) || !session || session.sessionId !== ctx.sessionManager.getSessionId() ||
			!localOrigin(ctx.model!.baseUrl))
			return { ...payload, metadata: next };
		const requestId = crypto.randomUUID();
		session.monitor.request(requestId, ctx.model!.baseUrl);
		return { ...payload, metadata: { ...next, aithread_progress: requestId } };
	});

	pi.on("input", (event, ctx) => {
		if (ctx.mode !== "tui" || !ctx.hasUI || event.source !== "interactive") return;
		const text = event.text.trim();
		if (text.startsWith("/") || (!text && !event.images?.length)) return;
		void remindMyTasks(ctx);
	});

	pi.on("before_agent_start", async (_event, ctx) => {
		const answer = await askGate({ hook_event_name: "UserPromptSubmit", cwd: ctx.cwd });
		if (!answer?.additionalContext) return;
		return { message: { customType: "aithread", content: answer.additionalContext, display: false } };
	});

	pi.on("tool_call", async (event, ctx) => {
		if (event.toolName === "bash" && interactive(ctx) && running && session?.sessionId === ctx.sessionManager.getSessionId())
			shells.add(event.toolCallId);
		if (!Object.hasOwn(EDIT_TOOLS, event.toolName)) return;
		const answer = await askGate({ hook_event_name: "PreToolUse", cwd: ctx.cwd, tool_name: event.toolName, tool_input: event.input });
		if (answer?.permissionDecision === "deny") return { block: true, reason: answer.permissionDecisionReason };
	});
}
