using System.Net;
using AIThread.API.Controllers;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public sealed class LearningPolicyTests
{
    private static ILearningPolicyStore Open(TempWorkspace workspace) => new LearningPolicyStore(workspace.Root);

    [Fact]
    public void ExplicitOptOutSurvivesRestartAndChangesToTheGlobalPolicy()
    {
        using var language = Lang.Use("en");
        using var workspace = new TempWorkspace();
        var project = Guid.NewGuid();
        var other = Guid.NewGuid();
        var store = Open(workspace);
        Assert.Equal(new LearningPolicy(), store.Get(project));
        Assert.True(store.GetSettings(project).CanOptIn);
        store.Save(project, new());
        var global = new LearningPolicy("automatic", true, true, true, true, 100_000, 15);
        store.Save(null, global, confirmPublishing: true);
        var restarted = Open(workspace);
        Assert.Equal(global, restarted.Get(other));
        Assert.Equal(new LearningPolicy(), restarted.Get(project));
        var snapshot = restarted.GetAll();
        Assert.False(snapshot[project].Background);
        Assert.Equal(global, snapshot[Guid.Empty]);
        restarted.Reset(project);
        var inherited = store.GetSettings(project);
        Assert.False(inherited.HasOverride);
        Assert.Equal(global, inherited.Policy);
        Assert.False(inherited.CanOptIn);
        Assert.DoesNotContain(project, store.GetAll().Keys);
    }

    [Theory]
    [InlineData("other", false, false, 30_000, 60)]
    [InlineData("manual", true, false, 30_000, 60)]
    [InlineData("observe", false, true, 30_000, 60)]
    [InlineData("automatic", false, false, 30_000, 60)]
    [InlineData("balanced", true, false, 0, 5)]
    [InlineData("balanced", true, false, 1_000_001, 5)]
    [InlineData("balanced", true, false, 1, 4)]
    [InlineData("balanced", true, false, 1, 1_441)]
    public void InvalidChangesNeverAlterTheSavedPolicy(string mode, bool background, bool share, int tokens, int minutes)
    {
        using var language = Lang.Use("en");
        using var workspace = new TempWorkspace();
        var project = Guid.NewGuid();
        var store = Open(workspace);
        var original = new LearningPolicy("observe", true, DailyTokens: 1, IntervalMinutes: 1_440);
        store.Save(project, original);
        var proposed = new LearningPolicy(mode, background, Share: share, DailyTokens: tokens, IntervalMinutes: minutes);
        Assert.Throws<AppValidationException>(() => store.Save(project, proposed));
        Assert.Equal(original, Open(workspace).Get(project));
    }

    [Fact]
    public async Task ConcurrentOptInCannotReplaceAnotherDecisionOrGrantTeamPermissions()
    {
        using var language = Lang.Use("en");
        using var workspace = new TempWorkspace();
        var project = Guid.NewGuid();
        var attempts = await Task.WhenAll(Task.Run(() => Open(workspace).TryEnableBalanced(project, false)),
            Task.Run(() => Open(workspace).TryEnableBalanced(project, true)));
        Assert.Single(attempts, accepted => accepted);
        var store = Open(workspace);
        Assert.Equal(new LearningPolicy("balanced", Background: attempts[1]), store.Get(project));
        Assert.False(store.GetSettings(project).CanOptIn);
        Assert.Equal(new LearningPolicy(), store.Get(Guid.NewGuid()));
        store.Save(null, new());
        Assert.False(Open(workspace).TryEnableBalanced(Guid.NewGuid(), true));
    }

    [Fact]
    public void DamagedStoreCannotGrantPublicationOrBeReplacedByOnboarding()
    {
        using var language = Lang.Use("en");
        using var workspace = new TempWorkspace();
        var file = workspace.Write("policies.db", "invalid database");
        var store = Open(workspace);
        var project = Guid.NewGuid();
        Assert.Equal(new LearningPolicy("observe"), store.Get(project));
        Assert.Throws<AppValidationException>(() => store.TryEnableBalanced(project, true));
        Assert.Throws<AppValidationException>(() => store.GetAll());
        Assert.Equal("invalid database", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("203.0.113.1", "localhost", "http://localhost", 403)]
    [InlineData("127.0.0.1", "other.invalid", "http://other.invalid", 403)]
    [InlineData("127.0.0.1", "localhost", "https://other.invalid", 403)]
    [InlineData("127.0.0.1", "localhost", "http://localhost", 404)]
    public async Task PolicyWritesRequireLocalRequestsAndRegisteredProjects(string ip, string host, string origin, int status)
    {
        using var language = Lang.Use("en");
        using var workspace = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        context.Request.Scheme = "http";
        context.Request.Host = new HostString(host);
        context.Request.Method = "PUT";
        context.Request.Headers.Origin = origin;
        var controller = new LearningPolicyController(Open(workspace), h.Service<IDbContextFactory<AIThreadDbContext>>())
        {
            ControllerContext = new ControllerContext(new ActionContext(context, new RouteData(), new ControllerActionDescriptor()))
        };
        var action = new ActionExecutingContext(controller.ControllerContext, [],
            new Dictionary<string, object?> { ["projectId"] = Guid.NewGuid() }, controller);
        await ((IAsyncActionFilter)controller).OnActionExecutionAsync(action,
            () => throw new InvalidOperationException("An unauthorized policy write reached the action."));
        Assert.Equal(status, Assert.IsAssignableFrom<ObjectResult>(action.Result).StatusCode);
    }

    [Fact]
    public async Task StaleOnboardingReturnsConflictAndPreservesAnExplicitManualChoice()
    {
        using var language = Lang.Use("en");
        using var workspace = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var store = Open(workspace);
        var controller = new LearningPolicyController(store, h.Service<IDbContextFactory<AIThreadDbContext>>());
        var selected = Assert.Single((await controller.Projects(CancellationToken.None)).Data!, p => p.Id == h.ProjectId);
        Assert.True(controller.Get(selected.Id).Data!.CanOptIn);
        store.Save(selected.Id, new LearningPolicy(DailyTokens: 1_000_000, IntervalMinutes: 5));
        var response = controller.EnableBalanced(selected.Id, new(Background: true));
        Assert.IsType<ConflictObjectResult>(response.Result);
        Assert.Equal(new LearningPolicy(DailyTokens: 1_000_000, IntervalMinutes: 5), store.Get(selected.Id));
    }
}
