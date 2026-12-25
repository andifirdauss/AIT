using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Memory;
using AIThread.Service.Business;
using AIThread.Service.Interfaces;

namespace AIThread.Tests;

public class BusinessEnvPresenceTests
{
    [Theory]
    [InlineData(GitChangeState.Discarded)]
    [InlineData(GitChangeState.Lost)]
    public async Task Tracked_sources_require_presence_in_each_registered_or_automatic_ref(GitChangeState state)
    {
        const string key = "github.com/org/demo";
        await using var harness = await OrchestrationHarness.CreateAsync();
        await using var git = await harness.Service<LongMemoryStore>().CreateGitAsync();
        git.ProjectEnvironments.Add(new ProjectEnvironment { ProjectKey = key, Name = "prod", Ref = "origin/main" });
        await git.SaveChangesAsync();

        var pages = harness.Service<IBusinessPageStore>();
        var wiki = harness.Service<IBusinessEnvService>();
        var source = Guid.NewGuid();
        var manual = new BusinessPageDraft(null, key, "Demo", "Greeter", "Greeting", null, "Greeter",
            "Hi.", true, null, BusinessEditKind.Manual, "AIT Test", null, []);
        var page = await pages.SaveAsync(manual, CancellationToken.None);
        var edit = manual with { Content = "Halo.", Summary = "New greeting", EditKind = BusinessEditKind.Ai, SourceThreadIds = [source] };
        await pages.SaveAsync(edit with { Id = page.Id, ExpectedVersion = 1 }, CancellationToken.None);

        // A manual edit after an absent first revision cannot make the page eligible.
        var other = await pages.SaveAsync(edit with { Title = "Other" }, CancellationToken.None);
        await pages.SaveAsync(manual with { Id = other.Id, Title = "Other", ExpectedVersion = 1 }, CancellationToken.None);

        async Task CheckAsync(string environment, bool available)
        {
            var current = await wiki.GetPageAsync(page.Id, environment);
            Assert.NotNull(current);
            Assert.Equal(available ? 2 : 1, current.Version);
            Assert.Equal(available ? edit.Content : manual.Content, current.Content);
            Assert.Equal(available ? edit.Summary : null, current.Summary);
            var dependent = await wiki.GetPageAsync(other.Id, environment);
            if (available) Assert.Equal(2, dependent?.Version);
            else Assert.Null(dependent);
        }

        // No tracking row yet: both refs accept the source, including its summary.
        await wiki.RefreshAsync(key);
        await CheckAsync("prod", true);
        await CheckAsync("develop", true);

        git.ThreadChanges.Add(new ThreadChange { Id = source, ProjectKey = key, State = state });
        await git.SaveChangesAsync();
        await wiki.RefreshAsync(key);
        await CheckAsync("prod", false);
        await CheckAsync("develop", false);

        git.ChangePresences.Add(new ChangePresence { ProjectKey = key, ThreadId = source, Environment = "develop" });
        await git.SaveChangesAsync();
        await wiki.RefreshAsync(key);
        await CheckAsync("prod", false);
        await CheckAsync("develop", true);

        git.ChangePresences.Add(new ChangePresence { ProjectKey = key, ThreadId = source, Environment = "prod" });
        await git.SaveChangesAsync();
        await wiki.RefreshAsync(key);
        await CheckAsync("prod", true);
    }
}
