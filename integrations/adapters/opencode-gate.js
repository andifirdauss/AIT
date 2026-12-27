// Shared by the OpenCode v1 and v2 entrypoints; the installer assembles one plugin file.
import { spawn } from "node:child_process";

const GATE = "__AIT_GATE__";
const EDIT_TOOLS = new Set(["edit", "write", "apply_patch"]);

// The gate's answer, or null. A failing gate means no opinion.
const askGate = (payload) =>
  new Promise((resolve) => {
    try {
      const child = spawn("node", [GATE], { stdio: ["pipe", "pipe", "ignore"], windowsHide: true });
      const timer = setTimeout(() => child.kill(), 3000);
      let output = "";
      child.stdout.on("data", (chunk) => (output += chunk));
      child.on("error", () => resolve(null));
      child.on("close", () => {
        clearTimeout(timer);
        try {
          resolve(JSON.parse(output).hookSpecificOutput ?? null);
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

async function guardEdit(directory, tool, args) {
  const answer = await askGate({
    hook_event_name: "PreToolUse",
    cwd: directory,
    tool_name: tool,
    tool_input: { file_path: args?.filePath ?? args?.path, patch: args?.patchText }
  });
  if (answer?.permissionDecision === "deny") throw new Error(answer.permissionDecisionReason);
}

function setAitHeaders(headers, sessionID, directory) {
  headers["X-AIThread-Session"] = sessionID;
  if (directory !== undefined) {
    headers["X-AIThread-Cwd"] = encodeURIComponent(directory);
    headers["X-AIThread-Cwd-Encoding"] = "uri";
  }
}
