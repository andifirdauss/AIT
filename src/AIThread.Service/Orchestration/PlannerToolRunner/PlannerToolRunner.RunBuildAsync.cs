using AIThread.Common.Enums;
using AIThread.Service.Verification;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private async Task<PlannerToolOutcome> RunBuildAsync(PlannerInput input, string? target, ThreadRecorder recorder, CancellationToken cancellationToken)
    {
        if (!input.Settings.BuildEnabled)
            return new PlannerToolOutcome("Error: building is disabled in the AIT settings.", null, true);
        var command = BuildCommandResolver.Resolve(input.Project.RootPath, input.Project.Modules, target, out var error);
        if (command is null) return new PlannerToolOutcome($"Error: {error}", null, true);
        var result = await buildRunner.RunAsync(command, TimeSpan.FromSeconds(input.Settings.BuildTimeoutSeconds), cancellationToken);
        recorder.Log(result.Passed ? ActivityLevel.Info : ActivityLevel.Warning, $"Planner → run_build `{command.Display}`: {BuildReport.Headline(result)}");
        return new PlannerToolOutcome(BuildReport.Format(result, input.Scope), null);
    }
}
