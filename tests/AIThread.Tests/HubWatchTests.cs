using AIThread.Service.Workspace;
using AIThread.Service.Workspace.Desktop;

namespace AIThread.Tests;

public sealed class HubWatchTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();
    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData(".aithread/context/CONTEXT.md")]
    [InlineData(".cursor/rules/ait.mdc")]
    [InlineData(".claude/projects/history.json")]
    [InlineData(".git/hooks/pre-commit.sh")]
    [InlineData(".env.production")]
    [InlineData("src/api/.env.local.json")]
    [InlineData("src/secrets/keys.ts")]
    [InlineData("appsettings.Production.json")]
    [InlineData("cloud/credentials.json")]
    [InlineData("cloud/prod.credentials.json")]
    [InlineData("cloud/prod-firebase-adminsdk-abcd.json")]
    [InlineData("prod/client_secret_123.json")]
    [InlineData("private/production.key")]
    [InlineData("src/obj/Debug/A.cs")]
    [InlineData("src\\BIN\\Debug\\A.cs")]
    [InlineData("app/node_modules/lib/index.ts")]
    [InlineData("app/wwwroot/lib/test.js")]
    [InlineData("public/a.min.js")]
    [InlineData("vendor/third.php")]
    [InlineData("../external.cs")]
    [InlineData("a/../external.cs")]
    [InlineData("C:\\outside\\file.cs")]
    [InlineData("/outside/file.cs")]
    [InlineData("bad\nname.cs")]
    public void Excludes_generated_third_party_sensitive_and_non_project_paths(string path) =>
        Assert.False(HubWatchPaths.IsSource(_workspace.Root, path));

    [Fact]
    public void One_save_burst_includes_deletes_and_both_sides_of_a_rename_but_not_directories()
    {
        var batch = new HubWatchBatch(_workspace.Root, files: false);
        _workspace.Write("src/new.cs", "class New {}");
        Directory.CreateDirectory(Path.Combine(_workspace.Root, "folder.md"));
        Record(batch, WatcherChangeTypes.Created, "src\\new.cs");
        Record(batch, WatcherChangeTypes.Changed, "src/new.cs");
        Record(batch, WatcherChangeTypes.Created, "folder.md");
        Record(batch, WatcherChangeTypes.Deleted, "src/deleted.cs");
        batch.Record(this, new RenamedEventArgs(WatcherChangeTypes.Renamed, _workspace.Root, "src/new.cs", "src/old.cs"));
        batch.Record(this, new RenamedEventArgs(WatcherChangeTypes.Renamed, _workspace.Root, "docs/page.md", ".aithread/x.md"));
        Assert.Equal(new[] { "docs/page.md", "src/deleted.cs", "src/new.cs", "src/old.cs" }, batch.TakeFiles().Order(StringComparer.Ordinal));
        Assert.Empty(batch.TakeFiles());
    }

    [Fact]
    public void Checkout_burst_does_not_starve_inbox_or_the_next_save()
    {
        var batch = new HubWatchBatch(_workspace.Root, files: true);
        batch.TakeRefresh();
        for (var i = 0; i < 500; i++) Record(batch, WatcherChangeTypes.Created, $"src/file{i}.ts");
        Record(batch, WatcherChangeTypes.Changed, ".aithread/inbox/report.json");
        Assert.True(batch.TakeRefresh());
        Assert.Equal(40, batch.TakeFiles().Count);
        Record(batch, WatcherChangeTypes.Changed, "src/current.ts");
        Assert.Equal("src/current.ts", Assert.Single(batch.TakeFiles()));
    }

    [Fact]
    public void Only_enabled_bridge_refreshes_on_startup_and_new_inbox_writes()
    {
        foreach (var enabled in new[] { false, true })
        {
            var batch = new HubWatchBatch(_workspace.Root, enabled);
            Assert.Equal(enabled, batch.TakeRefresh());
            Record(batch, WatcherChangeTypes.Changed, ".aithread/context/CONTEXT.md");
            Record(batch, WatcherChangeTypes.Deleted, ".aithread/inbox/accepted.json");
            Record(batch, WatcherChangeTypes.Created, ".aithread/inbox/archive/past.json");
            Record(batch, WatcherChangeTypes.Created, ".aithread/inbox/report.json.tmp");
            Assert.False(batch.TakeRefresh());
            batch.Record(this, new RenamedEventArgs(WatcherChangeTypes.Renamed, _workspace.Root,
                ".aithread\\inbox\\report.json", ".aithread/inbox/report.json.tmp"));
            Assert.Equal(enabled, batch.TakeRefresh());
            Record(batch, WatcherChangeTypes.Created, ".aithread/inbox/report.json");
            Record(batch, WatcherChangeTypes.Changed, ".aithread/inbox/report.json");
            Assert.Equal(enabled, batch.TakeRefresh());
            Assert.False(batch.TakeRefresh());
            Assert.Empty(batch.TakeFiles());
        }
    }

    [Fact]
    public async Task Resume_uses_local_tree_delta_in_project_subfolder_and_does_not_replay_disabled_changes()
    {
        await InitAsync();
        _workspace.Write("app/src/old.cs", "class Old {}");
        await CommitAsync();
        var project = Path.Combine(_workspace.Root, "app");
        var checkpointPath = Path.Combine(_workspace.Root, ".git", "test-watch");
        var observations = new List<(IReadOnlyList<string> Files, string Commit)>();
        Task Observe(IReadOnlyList<string> paths, string sha)
        {
            observations.Add((paths, sha));
            return Task.CompletedTask;
        }
        await new HubHeadCheckpoint(checkpointPath).PollAsync(project, Observe, default);
        Assert.Empty(observations);
        _workspace.Write("other/features.cs", "class Other {}");
        _workspace.Write("app/credentials.json", "{}");
        await CommitAsync();
        await new HubHeadCheckpoint(checkpointPath).PollAsync(project, Observe, default);
        Assert.Empty(observations);

        await GitAsync("mv", "app/src/old.cs", "app/src/new name.cs");
        await CommitAsync();
        _workspace.Write("app/src/another.cs", "class Another {}");
        await CommitAsync();
        var tip = await GitAsync("rev-parse", "HEAD");
        _workspace.Write("app/src/not-committed.cs", "class Local {}");
        var restarted = new HubHeadCheckpoint(checkpointPath);
        await restarted.PollAsync(project, Observe, default);
        await restarted.PollAsync(project, Observe, default);
        var observed = Assert.Single(observations);
        Assert.Equal(tip, observed.Commit);
        Assert.Equal(new[] { "src/another.cs", "src/new name.cs", "src/old.cs" }, observed.Files);

        restarted.Clear();
        await CommitAsync();
        await restarted.PollAsync(project, Observe, default);
        Assert.False(File.Exists(checkpointPath));
        await new HubHeadCheckpoint(checkpointPath).PollAsync(project, Observe, default);
        Assert.Single(observations);
    }

    [Fact]
    public async Task First_commit_after_unborn_head_survives_failed_delivery()
    {
        await InitAsync();
        var path = Path.Combine(_workspace.Root, ".git", "test-watch");
        var head = new HubHeadCheckpoint(path);
        var files = new List<string>();
        Task Observe(IReadOnlyList<string> paths, string sha)
        {
            files.AddRange(paths);
            return Task.CompletedTask;
        }
        await head.PollAsync(_workspace.Root, Observe, default);
        _workspace.Write("file.ts", "export const x = 1;");
        await CommitAsync();
        await Assert.ThrowsAsync<IOException>(() => head.PollAsync(_workspace.Root, (_, _) => throw new IOException(), default));
        await new HubHeadCheckpoint(path).PollAsync(_workspace.Root, Observe, default);
        Assert.Equal("file.ts", Assert.Single(files));
    }

    private void Record(HubWatchBatch batch, WatcherChangeTypes type, string path) =>
        batch.Record(this, new FileSystemEventArgs(type, _workspace.Root, path));

    private async Task InitAsync()
    {
        await GitAsync("init", "-b", "main");
        await GitAsync("config", "user.name", "AIT Test");
        await GitAsync("config", "user.email", "test@example.invalid");
        await GitAsync("config", "commit.gpgSign", "false");
        await GitAsync("config", "core.hooksPath", ".git/no-hooks");
    }

    private async Task CommitAsync()
    {
        await GitAsync("add", "-f", "--", ".");
        await GitAsync("commit", "-m", "test");
    }

    private async Task<string> GitAsync(params string[] arguments)
    {
        var result = await GitProcess.RunAsync(_workspace.Root, arguments, default, localOnly: true);
        Assert.True(result.Ok, result.Error);
        return result.Output.Trim();
    }
}
