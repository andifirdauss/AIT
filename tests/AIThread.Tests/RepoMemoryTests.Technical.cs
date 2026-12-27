using AIThread.Data.Memory;
using AIThread.Service.Implementations;
using AIThread.Service.Memory;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public sealed partial class RepoMemoryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LocalIndexDoesNotRequireAModelOrClaimBusinessCoverage(bool deep)
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var id = h.ProjectId;
        var rules = new LearningPolicyStore(state.Root);
        rules.Save(id, new("balanced"));
        var model = new EvidenceModel { Available = false };
        var scan = Create(h, state, model, new Clock(), rules);
        var status = deep ? await scan.DeepScanAsync(id, Ct) : await scan.ScanAsync(id, Ct);
        Assert.True(status.TechnicalOnly);
        Assert.True(status.IsStale);
        Assert.False(status.HasDraft);
        Assert.Empty(model.Inputs);
        var facts = await TechnicalMemory.ReadAsync(id, "git:scan-test", h.Project.Root, rules, Ct, state.Root);
        Assert.Equal("class CommittedOrder", Assert.Single(facts).Text);
        await using var wiki = await h.Service<BusinessMemoryStore>().CreateAsync(Ct);
        Assert.False(await wiki.BusinessPages.AnyAsync(Ct));
        rules.Save(id, new("manual"));
        Assert.Empty(await TechnicalMemory.ReadAsync(id, "git:scan-test", h.Project.Root, rules, Ct, state.Root));
    }
}
