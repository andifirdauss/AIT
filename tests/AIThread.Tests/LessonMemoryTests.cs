using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Cache;
using AIThread.Data.Memory;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public class LessonMemoryTests
{
    private const string Key = "github.com/org/shop";
    private const string Advice = "UT-0007 · Use an exclusive upper bound on a timestamp range.";

    [Fact]
    public async Task Later_planner_and_only_the_related_executor_reuse_a_shared_lesson_without_a_second_index_scan()
    {
        using var temp = new TempWorkspace();
        using var redis = new RedisConnectionProvider("127.0.0.1:1", NullLogger<RedisConnectionProvider>.Instance);
        using var store = new SwitchableShortMemoryStore(redis, "127.0.0.1:1", NullLoggerFactory.Instance);
        store.Configure(new MemoryStoreConnection(MemoryStoreProvider.Sqlite, Database: Path.Combine(temp.Root, "short.db"), Options: "Pooling=False"));
        await using var h = await OrchestrationHarness.CreateAsync(configureServices: services =>
        {
            services.AddSingleton(store);
            services.AddSingleton<IMemoryService, MemoryService>();
        });
        await h.AddStandardNodesAsync();
        var project = h.Service<IProjectService>();
        await project.SetKeyAsync(h.ProjectId, Key);
        var memory = h.Service<IMemoryService>();
        const string path = "src/ReturnsReport.cs";
        h.Project.Write(path, "class ReturnsReport {}");
        h.Project.Write(GreeterFile, Greeter);
        var origin = new ThreadRun { ProjectId = h.ProjectId, Status = ThreadStatus.Completed, UnitTestJson = new UnitTestReport { Outcome = UnitTestReport.Passed }.ToJson(),
            VerificationJson = new VerificationReport { Outcome = VerificationReport.Passed }.ToJson() };
        var other = new Project { Name = "Other", ProjectKey = "other", RootPath = Path.Combine(temp.Root, "other") };
        var clone = new Project { Name = "Clone", ProjectKey = Key, RootPath = Path.Combine(temp.Root, "clone") };
        await using (var db = await h.CreateDbAsync())
        {
            db.Projects.AddRange(other, clone);
            db.Threads.Add(origin);
            await db.SaveChangesAsync();
        }
        var lesson = new SaveMemoryRequest(MemoryType.Project, h.ProjectId, "Sales", MemoryKind.Lesson,
            ["UT0007", "SalesReport", "FilterTanggal", "Timestamp"], Advice);
        await Assert.ThrowsAsync<AppValidationException>(() => memory.AddShortAsync(lesson));
        Assert.Equal(0, await memory.SaveLessonsAsync(origin.Id, "other", [lesson], default));
        Assert.Equal(1, await memory.SaveLessonsAsync(origin.Id, Key, [lesson, lesson], default));
        Assert.Equal(0, await memory.SaveLessonsAsync(origin.Id, Key, [lesson], default));
        var item = Assert.Single((await memory.QueryAsync(new MemoryQuery(MemoryLevel.Long, null, clone.Id, null, Kind: MemoryKind.Lesson))).Items);
        Assert.Equal(origin.Id, item.SourceThreadId);
        await Assert.ThrowsAsync<AppValidationException>(() => memory.UpdateAsync(item.Level, item.Id, lesson with { Kind = MemoryKind.Rule }));
        var search = new MemorySearch(h.ProjectId, Text: "Tambahkan filter tanggal untuk laporan retur");
        Assert.Empty(await memory.GetLessonsAsync(search with { ProjectId = other.Id }, default));
        Assert.Empty(await memory.GetLessonsAsync(search with { Text = "Change color of the submit button" }, default));
        Assert.Equal(Advice, Assert.Single(await memory.GetLessonsAsync(search with { ProjectId = clone.Id, Text = "Check UT-0007" }, default)).Description);
        var router = h.Router;
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
        {
            Summary = "Update report and greeting", Tasks = [Step("T1", path, "Tambahkan filter tanggal"), Step("T2", GreeterFile, "Update greeting")]
        })).OnExecutor(path, ScriptedRouter.Edit("class ReturnsReport {}", "class ReturnsReport { public int Days = 1; }", "Updated"))
          .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Updated"))
          .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Done"));
        var (result, _) = await h.RunAsync(search.Text!);
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Contains(Advice, Assert.Single(router.CallsTo(ScriptedAgent.Planner)).LastUser);
        var calls = router.CallsTo(ScriptedAgent.Executor);
        Assert.Contains(Advice, Assert.Single(calls, c => c.LastUser.Contains(path)).LastUser);
        Assert.DoesNotContain(Advice, Assert.Single(calls, c => c.LastUser.Contains(GreeterFile)).LastUser);
        var measurement = Assert.Single(await h.Benchmark.GetPlannerThreadsAsync()).Measurement!;
        Assert.Equal((1, 1), (measurement.LongReads, measurement.BusinessReads));
        await using (var db = await h.CreateDbAsync())
        {
            await db.Threads.Where(t => t.Id == origin.Id).ExecuteUpdateAsync(u => u.SetProperty(t => t.GitState, GitChangeState.Lost));
            Assert.Empty(await memory.GetLessonsAsync(search, default));
            await db.Threads.Where(t => t.Id == origin.Id).ExecuteUpdateAsync(u => u.SetProperty(t => t.GitState, GitChangeState.Committed));
            Assert.Single(await memory.GetLessonsAsync(search, default));
            await db.Threads.Where(t => t.Id == origin.Id).ExecuteUpdateAsync(u => u.SetProperty(t => t.Status, ThreadStatus.RolledBack));
            Assert.Empty(await memory.GetLessonsAsync(search, default));
        }
        await memory.ForgetLessonsAsync(origin.Id, default);
        Assert.Null(await memory.GetAsync(item.Level, item.Id));
    }
}
