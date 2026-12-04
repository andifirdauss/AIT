namespace AIThread.Service.Orchestration;

public sealed partial class PlannerAgent
{
    // Only the original user request can opt in. Session history, tool results and approval replies cannot.
    private static bool CanPublish(PlannerInput input, PlannerRun run, string prompt) =>
        input.Settings.GitPublishEnabled && run.CanGit && PublishRequestPattern().IsMatch(prompt);
}
