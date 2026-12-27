using AIThread.Common.DTOs;
using AIThread.Service.Implementations;
using AIThread.Service.Models;

namespace AIThread.Tests;

public sealed partial class RepoMemoryTests
{
    [Fact]
    public async Task BackgroundBudgetDoesNotPreventStaticIndexOrManualScan()
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var rules = new LearningPolicyStore(state.Root);
        var model = new EvidenceModel();
        var scan = Create(h, state, model, new Clock(), rules);
        var id = h.ProjectId;
        var policy = new LearningPolicy("balanced", Background: true, DailyTokens: 1);
        Assert.False(await scan.CanLearnAsync(id, Ct));
        await scan.LearnAsync(id, policy, Ct);
        Assert.Empty(model.Inputs);
        rules.Save(id, policy);
        Assert.True(await scan.CanLearnAsync(id, Ct));
        await Assert.ThrowsAsync<AppValidationException>(() => scan.LearnAsync(id, policy, Ct));
        Assert.Empty(model.Inputs);
        Assert.Contains("CommittedOrder", await AIThread.Service.Memory.TechnicalMemory.ContextAsync(id, "git:scan-test",
            h.Project.Root, rules, null, Ct, state.Root));
        Assert.True((await scan.DeepScanAsync(id, Ct)).HasDraft);
        Assert.False(await scan.CanLearnAsync(id, Ct));
        Assert.Single(model.Inputs);
    }

    [Fact]
    public async Task ManualScanTakesPriorityOverWorkerForSameProject()
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var rules = new LearningPolicyStore(state.Root);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new DeepModel { OnFirstToken = ct => { entered.SetResult(); return Task.Delay(Timeout.Infinite, ct); } };
        var scan = Create(h, state, model, new Clock(), rules);
        var policy = new LearningPolicy("balanced", Background: true);
        rules.Save(h.ProjectId, policy);
        var background = scan.LearnAsync(h.ProjectId, policy, Ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var foreground = scan.ScanAsync(h.ProjectId, Ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => background.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True((await foreground).HasDraft);
    }
}
