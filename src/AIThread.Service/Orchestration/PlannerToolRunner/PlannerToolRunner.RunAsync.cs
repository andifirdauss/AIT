using System.Text.Json.Nodes;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    // Every answer leaves with its secrets masked: file contents already are (WorkspaceTools), this covers git, symbol
    // lookups, build and test output and memories. A path or name the model copied from masked output carries
    // placeholders: the tool gets the real text (the progress already showed the placeholders), the answer is masked again.
    public async Task<PlannerToolOutcome> RunAsync(
        string tool,
        JsonObject args,
        PlannerInput input,
        WorkspaceTools tools,
        HashSet<Guid> memoriesRead,
        string prefix,
        ThreadRecorder recorder,
        ClientProgress progress,
        CancellationToken cancellationToken)
    {
        if (input.AnswerOnly && !PlannerTools.CanInspect(tool))
            return new PlannerToolOutcome("Error: this tool is not available in a read-only investigation.", null, true);
        var real = (JsonObject)args.DeepClone();
        if (!PlannerTools.DatabaseReads.Contains(tool)) secrets.RestoreJson(real);
        if (input.GitOnly is not null && tool == PlannerTools.GitStatus && Str(real, "path") is { } target
            && !input.Scope.TryResolve(target, out _, out var error))
            return new PlannerToolOutcome($"Error: {secrets.Redact(error!)}", null, true);
        if (tool == PlannerTools.ReadFile)
        {
            var path = Str(real, "path") ?? string.Empty;
            var (from, to) = (Int(real, "startLine"), Int(real, "endLine"));
            var result = await recorder.Workflow.ReadAsync(tool, real, tools.Scope, ExecuteAsync, cancellationToken,
                (start, end) => ExecuteWithAsync(new JsonObject { ["path"] = path, ["startLine"] = start, ["endLine"] = end }));
            // Record only actual tool requests (including cache hits), not speculative reads or gap fills.
            if (!result.IsError && !result.Output.StartsWith("Error:", StringComparison.Ordinal) && tools.Scope.TryResolve(path, out var full, out _))
            {
                var start = Math.Max(1, from ?? 1);
                var relative = tools.Scope.ToRelative(full);
                functionCalls.Read(input.Project.ProjectId, input.Project.RootPath, relative, start, to ?? start + WorkspaceTools.MaxReadLines - 1);
                recorder.Investigation.Read(secrets.Redact(relative), start, to);
            }
            return result;
        }
        return WorkflowContext.CanCoalesce(tool)
            ? await recorder.Workflow.ReadAsync(tool, real, tools.Scope, ExecuteAsync, cancellationToken)
            : await ExecuteAsync();

        Task<PlannerToolOutcome> ExecuteAsync() => ExecuteWithAsync(real);

        async Task<PlannerToolOutcome> ExecuteWithAsync(JsonObject request)
        {
            var outcome = await RunToolAsync(tool, request, args, input, tools, memoriesRead, prefix, recorder, progress, cancellationToken);
            var output = tool == PlannerTools.CodeOutline
                ? secrets.RedactFile(string.Empty, outcome.Output, Security.SecretPolicy.Load(tools.Scope.Root).Keys)
                : secrets.Redact(outcome.Output);
            return outcome with { Output = output };
        }
    }
}
