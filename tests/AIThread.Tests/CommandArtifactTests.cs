using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public class CommandArtifactTests
{
    [Fact]
    public async Task Approved_generator_archives_only_new_or_changed_declared_outputs_not_ignored_inputs()
    {
        await using var h = await CreateAsync();
        h.Project.Write(".gitignore", "*.sql\n*.md\n");
        h.Project.Write("keep.md", "Original");
        var router = h.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.RunCommand, new
        {
            command = "echo SELECT 42 > report.sql", reason = "Generate a report", output_files = new[] { "report.sql", "keep.md" }
        })).On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Saved", Answer = "Ready" }));
        var (paused, _) = await h.RunAsync("Create report.sql", ThreadSource.ClaudeCode, "report-session");
        Assert.Equal(ThreadStatus.AwaitingInput, paused.Status);
        var archive = h.Service<IThreadArtifacts>();
        Assert.Empty((await archive.ListAsync(paused.ThreadId)).Versions);
        var (result, _) = await h.RunAsync("1", ThreadSource.ClaudeCode, "report-session");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        var path = Path.Combine(h.Project.Root, "report.sql");
        var bytes = await File.ReadAllBytesAsync(path);
        File.Delete(path);
        var version = Assert.Single((await archive.ListAsync(result.ThreadId)).Versions);
        Assert.Equal("report.sql", version.FilePath);
        await using var file = await archive.OpenAsync(result.ThreadId, version.VersionId);
        Assert.NotNull(file);
        using var output = new MemoryStream();
        await file.CopyToAsync(output);
        Assert.Equal(bytes, output.ToArray());
    }

    [Theory]
    [InlineData("../escape.md")]
    [InlineData(".env")]
    [InlineData("*.sql")]
    public async Task Invalid_paths_never_run_the_generator(string path)
    {
        await using var h = await CreateAsync();
        var router = h.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.RunCommand, new
        {
            command = "echo report > report.sql", output_files = new[] { path }
        })).On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Blocked", Answer = "Not run" }));
        var (result, _) = await h.RunAsync("Generate report");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.False(File.Exists(Path.Combine(h.Project.Root, "report.sql")));
        Assert.Empty((await h.Service<IThreadArtifacts>().ListAsync(result.ThreadId)).Versions);
    }
}
