using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;
using AIThread.Service.Workspace.Commands;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    // A read-only command runs at once; one that needs permission runs when a saved grant covers it, otherwise the
    // planner pauses with an approval request (the command runs when the developer allows it, RunApprovedCommandAsync).
    private async Task<PlannerToolOutcome> RunCommandAsync(PlannerInput input, JsonObject args, string prefix, ThreadRecorder recorder, ClientProgress progress,
        CancellationToken cancellationToken)
    {
        if (!input.Settings.CommandToolEnabled)
        {
            return new PlannerToolOutcome("Error: running commands is disabled in the AIT settings.", null, true);
        }

        var command = Str(args, "command");
        if (command is null) return new PlannerToolOutcome("Error: \"command\" is required.", null, true);
        var workingDirectory = input.Scope.Root;
        if (Str(args, "cwd") is { } cwd)
        {
            if (!input.Scope.TryResolveForRead(cwd, out var full, out var error)) return new PlannerToolOutcome($"Error: {error}", null, true);
            if (!Directory.Exists(full)) return new PlannerToolOutcome($"Error: the folder '{cwd}' does not exist.", null, true);
            workingDirectory = full;
        }

        if (input.GitOnly is { } operation && (input.Scope.ToRelative(workingDirectory) != "." || args["output_files"] is not null
            || !RequestText.MatchesGitOperation(operation, command)))
            return new PlannerToolOutcome("Error: use a single plain Git status check or the requested Git operation in the project root only.", null, true);

        var check = CommandPolicy.Classify(command, input.Scope, workingDirectory);
        List<string>? outputs = null;
        if (args["output_files"] != null)
        {
            if (args["output_files"] is not JsonArray { Count: <= 20 } files || prefix.Length > 0)
                return new PlannerToolOutcome("Error: only the planner can declare up to 20 output files.", null, true);
            outputs = [];
            foreach (var item in files)
            {
                if (item is not JsonValue value || !value.TryGetValue<string>(out var path) || string.IsNullOrWhiteSpace(path) ||
                    path.Length > 800 || path.IndexOfAny(['*', '?', ':']) >= 0 || path.Any(char.IsControl) || Path.IsPathRooted(path) ||
                    !input.Scope.TryResolve(path, out var full, out _) || !ThreadArtifactPaths.CanArchive(input.Scope, full))
                    return new PlannerToolOutcome("Error: use exact, unprotected output file paths relative to the project root.", null, true);
                if (!outputs.Contains(full, StringComparer.OrdinalIgnoreCase)) outputs.Add(full);
            }
            if (outputs.Count > 0 && check.Verdict != CommandVerdict.NeedsApproval)
                return new PlannerToolOutcome("Error: output_files is only for commands that create deliverables and require permission.", null, true);
        }
        if (check.Verdict != CommandVerdict.Refused)
        {
            if (ThreadTestPolicy.Skip(input.Request.Prompt) && ThreadTestPolicy.IsTestCommand(command))
                return new PlannerToolOutcome($"Error: {ThreadTestPolicy.Skipped}", null, true);
            if (outputs is not { Count: > 0 } && ThreadTestPolicy.TryDeferCommand(input.UnitTests, command, workingDirectory))
            {
                return new PlannerToolOutcome("AIT scheduled this package's test suite in the pipeline. It has not run yet. Do not run this command again or report a result before verification.", null);
            }
        }
        switch (check.Verdict)
        {
            case CommandVerdict.Refused:
                recorder.Log(ActivityLevel.Warning, Lang.T($"Planner → run_command ditolak: {check.Reason}", $"Planner → run_command refused: {check.Reason}"));
                await progress.NoticeAsync(Lang.T("Perintah ditolak oleh kebijakan AIT.", "AIT policy blocked the command."), cancellationToken);
                return new PlannerToolOutcome($"Error: the command was refused: {check.Reason}.", null, true);

            case CommandVerdict.NeedsApproval:
                // The developer sees (and a grant keeps) the command with its secrets masked; a pattern that held a secret
                // is not offered.
                var items = (check.Items ?? []).Select(i => i.Kind == ApprovalKind.Command
                    ? i with { Target = secrets.Redact(i.Target), Pattern = i.Pattern is { } pattern && secrets.Redact(pattern) == pattern ? pattern : null }
                    : i).ToList();
                if (!await AllGrantedAsync(input, items, recorder, cancellationToken))
                {
                    // A tools node (prefix set) leaves the command to its planner, which can ask.
                    if (prefix.Length > 0)
                    {
                        recorder.Log(ActivityLevel.Info, Lang.T($"Tools node → run_command butuh izin, diserahkan ke planner: {items[0].Target}", $"Tools node → run_command needs permission, left to the planner: {items[0].Target}"));
                        return new PlannerToolOutcome($"Error: this command needs the developer's permission ({check.Reason}), which a sub agent cannot ask for. Do without it, or name the command in report_findings so the planner can run it.", null, true);
                    }

                    if (!input.CanApprove)
                    {
                        return new PlannerToolOutcome($"Error: this command needs the developer's permission ({check.Reason}), and they cannot be asked from here. Do without it, or tell them in the summary which command to run themselves.", null, true);
                    }

                    var reason = Str(args, "reason");
                    var text = Lang.T("Planner ingin menjalankan perintah", "The planner wants to run a command") + (reason is null ? "." : $": {reason}") +
                               $"\n\n`{input.Scope.ToDisplay(workingDirectory)}` · " + Lang.T($"butuh izin karena: {check.Reason}", $"needs permission because: {check.Reason}");
                    recorder.Activity(Lang.T("Menunggu persetujuan", "Waiting for approval"), urgent: true);
                    recorder.Log(ActivityLevel.Info, Lang.T($"Planner minta izin menjalankan: {items[0].Target}", $"The planner asks permission to run: {items[0].Target}"));
                    if (outputs is { Count: > 0 }) text += Lang.T("\nCadangan lokal hasil: ", "\nLocal output backup: ") +
                        secrets.Redact(string.Join(", ", outputs.Select(input.Scope.ToRelative)));
                    var approval = new PlannerApproval(new ApprovalRequest(items, text), Command: new PendingCommand(command, workingDirectory, reason, OutputFiles: outputs));
                    return new PlannerToolOutcome(string.Empty, null, Question: PlannerQuestion.ForApproval(approval));
                }
                break;
        }

        return new PlannerToolOutcome(await ExecuteAsync(command, workingDirectory, input, recorder, outputs, cancellationToken), null);
    }
}
