// AIT for oh-my-pi: retains the prompt/edit gate and answers AIT questions in the TUI.
import { spawn } from "node:child_process";
import { readFile } from "node:fs/promises";
import { homedir } from "node:os";
import { join } from "node:path";
import type { ExtensionAPI, ExtensionContext } from "@oh-my-pi/pi-coding-agent";
import { Type } from "typebox";

const GATE = "__AIT_GATE__";
const EDIT_TOOLS = { edit: true, write: true, ast_edit: true, notebook: true };
const SELECT_TOOL = "ait_select";
const AIT_TOOL_ID = /^toolu_ait_[a-f0-9]{32}$/i;
const parameters = Type.Object({
	question: Type.String(),
	options: Type.Array(Type.Object({ label: Type.String(), description: Type.Optional(Type.String()) }), { minItems: 2, maxItems: 4 }),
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

const cliSettings = join(process.env.LOCALAPPDATA ?? join(homedir(), "AppData", "Local"), "AIThread", "cli.json");

async function remindMyTasks(ctx: ExtensionContext): Promise<void> {
	try {
		const settings = await readFile(cliSettings, "utf8").then(text => JSON.parse(text.replace(/^\uFEFF/, "")), () => null);
		const configured = settings?.Port;
		const port = Number.isInteger(configured) && configured > 0 && configured <= 65535 ? configured : 5225;
		const options = { proxy: false, redirect: "error" as const, signal: AbortSignal.timeout(500) };
		const response = await fetch(`http://127.0.0.1:${port}/api/my-tasks/count`, options);
		if (!response.ok) return;
		const result = await response.json();
		if (result?.success === true && Number.isSafeInteger(result.data) && result.data > 0) {
			ctx.ui.notify(settings?.Language === "en" ? `My Tasks: ${result.data}` : `Tugas Saya: ${result.data}`, "info");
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
			options.push({ label: other });
			const selected = await ctx.ui.select(args.question, options, { signal });
			if (signal?.aborted) return choiceResult(cancelled);
			if (selected === other) {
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
		return { ...payload, metadata: { ...metadata, aithread_choice: "omp-v1" } };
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
		if (!Object.hasOwn(EDIT_TOOLS, event.toolName)) return;
		const answer = await askGate({ hook_event_name: "PreToolUse", cwd: ctx.cwd, tool_name: event.toolName, tool_input: event.input });
		if (answer?.permissionDecision === "deny") return { block: true, reason: answer.permissionDecisionReason };
	});
}
