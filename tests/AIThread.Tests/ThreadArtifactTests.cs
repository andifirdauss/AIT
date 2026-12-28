using AIThread.API.Controllers;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public class ThreadArtifactTests
{
    [Fact]
    public async Task Versions_survive_deletion_and_reopening_the_store_without_reading_the_workspace()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var store = harness.Service<IThreadArtifacts>();
        var scope = new WorkspaceScope(harness.Project.Root);
        var thread = Guid.NewGuid();
        var path = harness.Project.Write("out/résumé.xlsx", "");
        var binary = new byte[(1 << 20) + 53];
        new Random(27).NextBytes(binary);
        await File.WriteAllBytesAsync(path, binary);
        Assert.Null(await store.ArchiveAsync(thread, scope, path));
        var first = Assert.Single((await store.ListAsync(thread)).Versions);
        Assert.Equal("out/résumé.xlsx", first.FilePath);
        Assert.Equal(binary.LongLength, first.Bytes);

        await File.WriteAllBytesAsync(path, []);
        Assert.Null(await store.ArchiveAsync(thread, scope, path, []));
        File.Delete(path);
        var reopened = ActivatorUtilities.CreateInstance<ThreadArtifacts>(harness.Services);
        var second = Assert.Single((await reopened.ListAsync(thread)).Versions, v => v.VersionId != first.VersionId);
        Assert.Empty(await ReadAsync(reopened, thread, second.VersionId));
        Assert.Equal(binary, await ReadAsync(reopened, thread, first.VersionId));
        Assert.Null(await reopened.OpenAsync(Guid.NewGuid(), first.VersionId));
        Assert.Null(await reopened.OpenAsync(thread, Guid.NewGuid()));

        using var output = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = harness.Services };
        context.Response.Body = output;
        var controller = new ThreadArtifactsController(reopened) { ControllerContext = new ControllerContext { HttpContext = context } };
        await controller.Download(thread, first.VersionId, default);
        Assert.Equal("application/octet-stream", context.Response.ContentType);
        var disposition = context.Response.GetTypedHeaders().ContentDisposition;
        Assert.Equal("attachment", disposition!.DispositionType.Value);
        Assert.Equal("résumé.xlsx", disposition.FileNameStar.Value);
        Assert.Equal(binary, output.ToArray());
    }

    [Fact]
    public async Task Renamed_swapped_and_corrupt_copies_cannot_escape_their_thread_or_version()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var store = harness.Service<IThreadArtifacts>();
        var scope = new WorkspaceScope(harness.Project.Root);
        var root = harness.Service<IOptions<ThreadArtifactStorage>>().Value.Root;
        var thread = Guid.NewGuid();
        var other = Guid.NewGuid();
        const string text = "Confidential report: Q4 totals";
        var path = harness.Project.Write("yearly-report.md", text);
        Assert.Null(await store.ArchiveAsync(thread, scope, path));
        var version = Assert.Single((await store.ListAsync(thread)).Versions);
        var folder = Path.Combine(root, thread.ToString("N"));
        var blob = Assert.Single(Directory.GetFiles(folder));
        var encrypted = await File.ReadAllBytesAsync(blob);
        Assert.Equal(-1, encrypted.AsSpan().IndexOf("Confidential report: Q4 totals"u8));
        Assert.Equal(-1, encrypted.AsSpan().IndexOf("yearly-report.md"u8));
        var renamed = Guid.NewGuid();
        File.Copy(blob, Path.Combine(folder, $"{renamed:N}.ait"));
        Assert.Null(await store.OpenAsync(thread, renamed));
        File.Copy(blob, Path.Combine(Directory.CreateDirectory(Path.Combine(root, other.ToString("N"))).FullName, Path.GetFileName(blob)));
        Assert.Null(await store.OpenAsync(other, version.VersionId));
        var index = await store.ListAsync(thread);
        Assert.True(index.Incomplete);
        Assert.Equal(version, Assert.Single(index.Versions));
        var wrongKey = new ThreadArtifacts(new EphemeralDataProtectionProvider(), harness.Service<IActivityLogService>(),
            harness.Service<IOptions<ThreadArtifactStorage>>());
        Assert.Null(await wrongKey.OpenAsync(thread, version.VersionId));
        encrypted[^1] ^= 1;
        await File.WriteAllBytesAsync(blob, encrypted);
        await using var corrupt = await store.OpenAsync(thread, version.VersionId);
        Assert.NotNull(corrupt);
        using var output = new MemoryStream();
        await Assert.ThrowsAsync<System.Security.Cryptography.CryptographicException>(() => corrupt.CopyToAsync(output));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task Credential_files_project_denials_and_unapproved_paths_are_not_copied()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        using var outside = new TempWorkspace();
        harness.Project.Write(".aithread/project.json", """{"secrets":{"allow":["test.pem"],"deny":["private/**"]}}""");
        var scope = new WorkspaceScope(harness.Project.Root);
        var store = harness.Service<IThreadArtifacts>();
        var thread = Guid.NewGuid();
        foreach (var path in new[] { "test.pem", "config/.env.local", "secrets.json", "private/report.md" })
            Assert.NotNull(await store.ArchiveAsync(thread, scope, harness.Project.Write(path, "private")));
        var external = outside.Write("extra.sql", "select 1;");
        Assert.NotNull(await store.ArchiveAsync(thread, scope, external));
        Assert.Empty((await store.ListAsync(thread)).Versions);
        scope.AllowWrites([external]);
        Assert.Null(await store.ArchiveAsync(thread, scope, external));
        Assert.Equal("extra.sql", Assert.Single((await store.ListAsync(thread)).Versions).FilePath);
    }

    [Fact]
    public async Task Links_in_project_or_archive_are_not_followed()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        using var outside = new TempWorkspace();
        outside.Write("report.md", "private");
        var scope = new WorkspaceScope(harness.Project.Root);
        var store = harness.Service<IThreadArtifacts>();
        var thread = Guid.NewGuid();
        var link = Path.Combine(scope.Root, "alias");
        try { Directory.CreateSymbolicLink(link, outside.Root); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }
        catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314) { return; }
        Assert.NotNull(await store.ArchiveAsync(thread, scope, Path.Combine(link, "report.md")));
        var root = harness.Service<IOptions<ThreadArtifactStorage>>().Value.Root;
        Directory.CreateDirectory(root);
        Directory.CreateSymbolicLink(Path.Combine(root, thread.ToString("N")), outside.Root);
        Assert.NotNull(await store.ArchiveAsync(thread, scope, harness.Project.Write("report.md", "normal")));
        Assert.Empty((await store.ListAsync(thread)).Versions);
        Assert.Single(Directory.GetFiles(outside.Root));
    }

    [Fact]
    public async Task Storage_failure_warns_without_breaking_the_write_or_rollback()
    {
        using var temp = new TempWorkspace();
        var blocked = temp.Write("not-a-folder", "x");
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: services =>
            services.Configure<ThreadArtifactStorage>(o => o.Root = blocked));
        await harness.AddStandardNodesAsync();
        const string path = "report.md";
        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            { Summary = "Write a report.", Tasks = [Step("T1", path, "Write a report.", "create")] }))
            .OnExecutor(path, ScriptedRouter.Create("# Report", "Written."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Written."));
        var (result, observer) = await harness.RunAsync("Create report.md");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Contains("# Report", harness.ReadFile(path));
        string? warning = null;
        var log = harness.Service<IActivityLogQueue>().Reader;
        while (log.TryRead(out var entry))
            if (entry.ThreadId == result.ThreadId && entry.Category == "thread-artifacts" && entry.Level == ActivityLevel.Warning)
                warning = entry.Message;
        Assert.NotNull(warning);
        Assert.Contains(warning, observer.Final);
        await harness.Rollback.RollbackAsync(result.ThreadId);
        Assert.False(File.Exists(Path.Combine(harness.Project.Root, path)));
    }

    [Fact]
    public async Task Retry_adds_only_new_outputs_and_keeps_completed_versions_outside_git()
    {
        await using var harness = await CreateAsync();
        const string path = "notes.md";
        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Update the greeting and document it.",
                Tasks = [Step("T1", GreeterFile, "Return Halo."), Step("T2", path, "Document the change.", "create", "T1")]
            }))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Updated."))
            .OnExecutor(path, _ => throw new NineRouterException("Bad gateway", 502))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Partial."));
        var (first, _) = await harness.RunAsync("Update the greeting and document it.");
        var store = harness.Service<IThreadArtifacts>();
        var successful = Assert.Single((await store.ListAsync(first.ThreadId)).Versions);
        var edited = await File.ReadAllBytesAsync(Path.Combine(harness.Project.Root, GreeterFile));
        Assert.Equal(GreeterFile, successful.FilePath);
        router.OnExecutor(path, ScriptedRouter.Create("# Greeting", "Written."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Done."));
        var (retried, _) = await harness.RetryAsync(first.ThreadId);
        var notes = await File.ReadAllBytesAsync(Path.Combine(harness.Project.Root, path));
        await harness.Rollback.RollbackAsync(retried.ThreadId);
        var versions = (await store.ListAsync(first.ThreadId)).Versions;
        Assert.Equal(2, versions.Count);
        Assert.Contains(successful, versions);
        Assert.Equal(edited, await ReadAsync(store, first.ThreadId, successful.VersionId));
        Assert.Equal(notes, await ReadAsync(store, first.ThreadId, versions.Single(v => v.FilePath == path).VersionId));
    }

    private static async Task<byte[]> ReadAsync(IThreadArtifacts store, Guid thread, Guid version)
    {
        await using var backup = await store.OpenAsync(thread, version);
        Assert.NotNull(backup);
        using var copy = new MemoryStream();
        await backup.CopyToAsync(copy);
        return copy.ToArray();
    }
}
