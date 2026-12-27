using AIThread.Service.Discovery;

namespace AIThread.Tests;

public class RepositoryDiscoverySafetyTests
{
    [Fact]
    public void Search_returns_only_marker_roots_inside_depth_limit_without_opening_files()
    {
        using var workspace = new TempWorkspace();
        var marker = workspace.Write("Payments/.git", "gitdir: ../../external");
        workspace.Write("Payments/src/sub/package.json", "{}");
        workspace.Write("division/team/Orders/Orders.slnx", "");
        workspace.Write("division/team/other/Deep/package.json", "{}");
        workspace.Write("node_modules/ignored/package.json", "{}");
        workspace.Write("Other/Program.cs", "");
        using var locked = File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var root = Path.GetFullPath(workspace.Root);
        Assert.Equal(root, RepositoryFolders.Validate(workspace.Root + Path.DirectorySeparatorChar));
        Assert.Equal(new[] { Path.Combine(root, "Payments"), Path.Combine(root, "division", "team", "Orders") },
            RepositoryFolders.Find(workspace.Root, default));
        Assert.Null(RepositoryRemote.Local(Path.Combine(root, "Payments")));
    }

    [Fact]
    public void Rejects_drive_home_system_network_and_relative_paths_before_search()
    {
        using var workspace = new TempWorkspace();
        string[] invalid = [Path.GetPathRoot(workspace.Root)!, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            OperatingSystem.IsWindows() ? Environment.SystemDirectory : "/etc", @"\\server\share\repo", "//server/share/repo", ".", ""];
        foreach (var path in invalid)
        {
            Assert.Throws<InvalidOperationException>(() => RepositoryFolders.Validate(path));
            Assert.Empty(RepositoryFolders.Find(path, default));
        }
        Assert.ThrowsAny<OperationCanceledException>(() => RepositoryFolders.Find(workspace.Root, new CancellationToken(true)));
    }

    [Fact]
    public void Linked_ancestors_are_not_accepted_as_workspace_or_origin()
    {
        using var workspace = new TempWorkspace();
        using var outside = new TempWorkspace();
        outside.Write("child/.git/config", "[remote \"origin\"]\nurl = https://example.org/team/hidden.git");
        var link = Path.Combine(workspace.Root, "alias");
        try { Directory.CreateSymbolicLink(link, outside.Root); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }
        catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314) { return; }
        var child = Path.Combine(link, "child");
        Assert.Throws<InvalidOperationException>(() => RepositoryFolders.Validate(child));
        Assert.Empty(RepositoryFolders.Find(workspace.Root, default));
        Assert.Null(RepositoryRemote.Local(child));
    }

    [Theory]
    [InlineData("PaymentService", "payment.api", true)]
    [InlineData("order-management", "git@example.org:team/Order.Management.git", true)]
    [InlineData("Orders", "PreOrders.API", false)]
    [InlineData("API", "service", false)]
    public void Name_matching_uses_whole_repository_stems(string hint, string repository, bool expected) =>
        Assert.Equal(expected, RepositoryFolders.Matches(hint, repository));

    [Theory]
    [InlineData("https://name:p%40ss@GIT.EXAMPLE.ORG:8443/Team/Repo.git?auth=private#more", "https://git.example.org:8443/Team/Repo.git")]
    [InlineData("git@git.example.org:Team/Repo.git", "https://git.example.org/Team/Repo.git")]
    [InlineData("ssh://git@git.example.org:22/Team/Repo", "https://git.example.org/Team/Repo")]
    [InlineData("git@ssh.dev.azure.com:v3/org/Team/Repo", "https://dev.azure.com/org/Team/_git/Repo")]
    [InlineData("https://git.example.org/team/../private", null)]
    [InlineData("https://git.example.org/team/%2E%2E/secret", null)]
    [InlineData("https://git.example.org/team/ghp_secret/repo", null)]
    [InlineData("https://git.example.org/repo\n--upload-pack=cmd", null)]
    [InlineData("https://127.0.0.1/repo", null)]
    [InlineData("file:///tmp/repo", null)]
    [InlineData("ext::cmd", null)]
    [InlineData("--upload-pack=cmd", null)]
    public void Only_sanitized_https_coordinates_survive(string input, string? expected) =>
        Assert.Equal(expected, RepositoryRemote.Normalize(input));

    [Fact]
    public void Local_origin_ignores_includes_push_urls_and_other_remotes()
    {
        using var workspace = new TempWorkspace();
        workspace.Write(".git/config", """
            [remote "other"]
              url = https://git.example.org/team/other
            [include]
              path = ../elsewhere
            [remote "origin"]
              pushurl = https://git.example.org/team/push
              url = "https://name:password@git.example.org/team/Repo?token=hidden"
            """);
        Assert.Equal("https://git.example.org/team/Repo", RepositoryRemote.Local(workspace.Root));
        workspace.Write(".git/config", "[remote \"origin\"]\nurl = https://git.example.org/team/Repo\n" + new string(' ', 131072));
        Assert.Null(RepositoryRemote.Local(workspace.Root));
    }

    [Fact]
    public async Task Clone_rejects_unsafe_input_and_existing_destination_without_modifying_it()
    {
        using var workspace = new TempWorkspace();
        var file = workspace.Write("existing/keep.txt", "original");
        const string remote = "https://git.example.org/team/repo.git";
        await Assert.ThrowsAsync<InvalidOperationException>(() => RepositoryRemote.CloneAsync(remote, Path.GetDirectoryName(file)!, default));
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => RepositoryRemote.CloneAsync("ext::password", Path.Combine(workspace.Root, "new"), default));
        Assert.DoesNotContain("ext::password", failure.Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RepositoryRemote.CloneAsync(remote, workspace.Root, new CancellationToken(true)));
        Assert.Equal("original", File.ReadAllText(file));
        Assert.Single(Directory.GetFileSystemEntries(workspace.Root));
    }
}
