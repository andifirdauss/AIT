using System.Text;
using AIThread.API.Controllers;
using AIThread.API.Infrastructure;
using AIThread.Common.Chat;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace AIThread.Tests;

public class MyTaskReplyTests
{
    private static TaskReplyAttachment File(int slot, string name, string text) =>
        new(slot, name, Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task Attachments_are_redacted_and_sent_only_to_the_confirmed_turn_in_marker_order()
    {
        using var folder = new TempWorkspace();
        var tasks = new MyTaskService(folder.Root);
        await using var h = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<IMyTaskService>(tasks));
        await h.AddNodeAsync(NodeRole.Planner, "planner-model");
        h.Service<ISecretGuard>().Configure(true, true);
        var session = ChatSessionKey.New();
        var router = h.Router;
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Initial", Answer = "Initial answer" }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Follow-up", Answer = "Updated answer" }));
        var (first, _) = await h.RunAsync("Explain the design", ThreadSource.Dashboard, session);
        var task = await tasks.CreateAsync(new("Explain the design", ThreadId: first.ThreadId));
        var api = ActivatorUtilities.CreateInstance<MyTasksController>(h.Services);
        var gif = File(4, "first.gif", "GIF89aABC");
        var second = File(1, "second.gif", "GIF89aXYZ");
        var text = File(3, "appsettings.json", "{\"Title\":\"MarkerTest\",\"Password\":\"Sup3r#Secret\"}");
        var reply = new MyTasksController.ContinueWorkRequest(first.ThreadId,
            "Adjust [Gambar #4] using [File #3: appsettings.json] and [Image #1]", [second, text, gif]);
        var next = (await api.ContinueWork(task.Id, reply, default)).Value!.Data;
        Assert.NotEqual(first.ThreadId, next);
        Assert.IsType<ConflictObjectResult>((await api.ContinueWork(task.Id, reply, default)).Result);
        var detail = h.Service<IThreadService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while ((await detail.GetDetailAsync(next, timeout.Token))?.Summary.Status is not (ThreadStatus.Completed or ThreadStatus.Failed or ThreadStatus.Cancelled))
            await Task.Delay(20, timeout.Token);
        var run = await h.LoadThreadAsync(next);
        Assert.Equal(ThreadStatus.Completed, run.Status);
        Assert.Equal(session, run.SessionId);
        Assert.Equal("Adjust [Image #1] using [File #3: appsettings.json] and [Image #2]", run.Prompt);
        var brief = router.CallsTo(ScriptedAgent.Planner).Last().LastUser;
        Assert.Contains("MarkerTest", brief);
        Assert.DoesNotContain("Sup3r#Secret", brief);
        Assert.Contains(gif.Data, brief);
        Assert.True(brief.IndexOf(gif.Data, StringComparison.Ordinal) < brief.IndexOf(second.Data, StringComparison.Ordinal));
        Assert.Equal(first.ThreadId, Assert.Single((await tasks.GetAsync(task.Id))!.PreviousThreadIds!));
    }

    [Fact]
    public async Task Unreferenced_credential_binary_oversized_or_duplicate_files_cannot_start_work()
    {
        using var folder = new TempWorkspace();
        var tasks = new MyTaskService(folder.Root);
        await using var h = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<IMyTaskService>(tasks));
        await h.AddNodeAsync(NodeRole.Planner, "planner-model");
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan { Summary = "Initial", Answer = "Ready" }));
        var (first, _) = await h.RunAsync("Explain the project");
        var task = await tasks.CreateAsync(new("Explain the project", ThreadId: first.ThreadId));
        var api = ActivatorUtilities.CreateInstance<MyTasksController>(h.Services);
        async Task Invalid(string message, params TaskReplyAttachment[] files) =>
            await Assert.ThrowsAsync<AppValidationException>(() => api.ContinueWork(task.Id, new(first.ThreadId, message, files), default));
        var valid = File(1, "note.txt", "hello");
        const string marker = "[File #1: note.txt]";
        await Invalid("no marker", valid);
        await Invalid(marker, valid, valid);
        await Invalid("[File #1: credentials.json]", File(1, "credentials.json", "{}"));
        await Invalid(marker, File(1, "note.txt", "binary\0data"));
        await Invalid(marker, File(1, "note.txt", new string('a', 32769)));
        await Invalid(marker, valid with { Data = "not base64" });
        await Invalid("[Image #1]", valid);
        Assert.Equal(first.ThreadId, (await tasks.GetAsync(task.Id))!.ThreadId);
        Assert.Single(h.Router.CallsTo(ScriptedAgent.Planner));
    }
}
