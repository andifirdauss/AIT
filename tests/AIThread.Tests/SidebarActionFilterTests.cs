using AIThread.API;
using AIThread.Data.Messaging;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AIThread.Tests;

public sealed class SidebarActionFilterTests
{
    [Theory]
    [InlineData("POST", "Memories", "Consolidate", "memory", "ConsolidateMemory")]
    [InlineData("POST", "Business", "Preview", "businessMemory", "PreviewWiki")]
    [InlineData("POST", "MemoryHistory", "Restore", "memory", "RestoreMemory")]
    [InlineData("POST", "SetupAssistant", "Preset", "setup", "SetupPreset")]
    [InlineData("POST", "CliIntegrations", "Toggle", "cli", "ToggleCli")]
    [InlineData("PUT", "Settings", "UpdateLanguage", "setting", "SaveSettings")]
    [InlineData("POST", "MemoryStorage", "ResolveConflict", "setting", "ResolveConflict")]
    [InlineData("PUT", "SkillGate", "SetDelegation", "setting", "SaveDelegation")]
    [InlineData("DELETE", "Projects", "Delete", "project", "DeleteProject")]
    [InlineData("POST", "Discovery", "Analyze", "project", "QueueIntegrations")]
    [InlineData("POST", "ProjectDatabases", "Restore", "project", "RestoreDatabase")]
    [InlineData("POST", "Nodes", "TestBackground", "node", "TestNode")]
    [InlineData("DELETE", "NodeGroups", "Delete", "node", "ConfigureGroup")]
    [InlineData("POST", "Skills", "Sync", "skill", "QueueSkill")]
    [InlineData("PATCH", "MyTasks", "Metadata", "myTasks", "UpdateTask")]
    [InlineData("GET", "Memories", "Stats", null, null)]
    [InlineData("GET", "Memories", "Consolidate", null, null)]
    [InlineData("POST", "KnowledgeInbox", "Reminder", null, null)]
    [InlineData("POST", "Nodes", "Benchmark", null, null)]
    [InlineData("POST", "Business", "Digest", null, null)]
    [InlineData("POST", "TechnicalMemory", "Index", null, null)]
    [InlineData("POST", "Untracked", "Create", null, null)]
    public async Task Only_mapped_writes_have_a_lease_during_the_action(
        string method, string controller, string action, string? area, string? operation)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEventBus, InProcessEventBus>();
        services.AddSingleton<ISidebarActivity, SidebarActivity>();
        services.AddControllers().AddApiControllers();
        using var provider = services.BuildServiceProvider();
        var tracker = provider.GetRequiredService<ISidebarActivity>();
        var factory = Assert.Single(provider.GetRequiredService<IOptions<MvcOptions>>().Value.Filters.OfType<TypeFilterAttribute>(),
            f => f.ImplementationType.Name == "SidebarActionFilter");
        var filter = Assert.IsAssignableFrom<IAsyncActionFilter>(factory.CreateInstance(provider));
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.Method = method;
        var descriptor = new ControllerActionDescriptor { ControllerName = controller, ActionName = action };
        var context = new ActionContext(http, new RouteData(), descriptor);
        var instance = new object();
        var executing = new ActionExecutingContext(context, [], new Dictionary<string, object?>(), instance);
        var calls = 0;
        SidebarWork? active = null;

        await filter.OnActionExecutionAsync(executing, () =>
        {
            calls++;
            if (area is null)
            {
                Assert.Empty(tracker.Snapshot());
                Assert.Empty(tracker.WorkSnapshot());
            }
            else
            {
                Assert.Equal([area], tracker.Snapshot());
                active = Assert.Single(tracker.WorkSnapshot());
                Assert.Equal([area], active.Areas);
                Assert.Equal(operation, active.Operation);
                Assert.Null(active.EndedAt);
            }
            return Task.FromResult(new ActionExecutedContext(context, [], instance));
        });

        Assert.Equal(1, calls);
        Assert.Empty(tracker.Snapshot());
        if (active is null) Assert.Empty(tracker.WorkSnapshot());
        else
        {
            var ended = Assert.Single(tracker.WorkSnapshot());
            Assert.Equal(active.Id, ended.Id);
            Assert.NotNull(ended.EndedAt);
        }
    }
}
