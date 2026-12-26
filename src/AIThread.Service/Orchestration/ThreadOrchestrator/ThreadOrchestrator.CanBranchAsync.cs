using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private async Task<bool> CanBranchAsync(PlannerInput input, ThreadRecorder recorder, CancellationToken token)
    {
        // Switching branches affects the whole worktree. Never do it while another local thread is running,
        // after the plan started writing, on a different HEAD or with uncommitted/untracked files.
        if (!input.Settings.GitPublishEnabled || registry.ActiveCount != 1 || input.Stream!.Executed > 0
            || recorder.Thread.GitBaseCommit is not { } expected || !GitTools.IsRepository(input.Scope.Root)) return false;
        // A nested project may share a worktree with other registered roots; never switch their branch.
        var prefix = await GitProcess.RunAsync(input.Scope.Root, ["rev-parse", "--show-prefix"], token);
        if (!prefix.Ok || prefix.Output.Trim().Length != 0) return false;
        var head = await new GitTools(input.Scope).HeadAsync(token);
        if (head.Commit != expected || head.Branch != recorder.Thread.GitBranch) return false;
        var status = await GitProcess.RunAsync(input.Scope.Root, ["status", "--porcelain", "--untracked-files=normal"], token);
        return status.Ok && status.Output.Length == 0 && registry.ActiveCount == 1;
    }
}
