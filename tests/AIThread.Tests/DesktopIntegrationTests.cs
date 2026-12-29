using System.Text.Json.Nodes;
using AIThread.Common.Localization;
using AIThread.Service.Desktop;
using Tomlyn;
using Tomlyn.Model;

namespace AIThread.Tests;

public sealed class DesktopIntegrationTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();
    private readonly Guid _id = Guid.NewGuid();
    private readonly DesktopPaths _paths;
    private string Name => $"ait-{_id:N}";
    private string Root => Path.Combine(_workspace.Root, "repo");
    private string Mcp => Path.Combine(Root, ".cursor", "mcp.json");
    private string Codex => Path.Combine(Root, ".codex", "config.toml");
    private string Hooks => Path.Combine(Root, ".cursor", "hooks.json");
    private string Rule => Path.Combine(Root, ".cursor", "rules", "ait-knowledge.mdc");

    public DesktopIntegrationTests()
    {
        Directory.CreateDirectory(Root);
        _paths = new(_workspace.Write("AIT's $home/AIThread.exe", ""), null, Path.Combine(_workspace.Root, "state"), true,
            Path.Combine(_workspace.Root, "profile", "Claude", "claude_desktop_config.json"), true);
    }

    public void Dispose() => _workspace.Dispose();

    private (bool Cursor, bool Claude, bool Codex, bool Antigravity, string[] Warnings, string[] Cli) Save(bool cursor = true, bool claude = true,
        bool files = true, int port = 5225, DesktopPaths? paths = null, bool codex = false, bool antigravity = false) =>
        DesktopIntegration.Configure(_id, Root, port, cursor, claude, files, paths ?? _paths, codex, antigravity);

    private static JsonObject Read(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    private static JsonArray Prompts(string path) => Read(path)["hooks"]!["beforeSubmitPrompt"]!.AsArray();

    [Fact]
    public void Configure_scopes_each_server_quotes_the_hook_and_unlinks_without_leaving_generated_files()
    {
        using var language = Lang.Use("en");
        var linked = Save();
        Assert.True(linked.Cursor);
        Assert.True(linked.Claude);
        Assert.False(linked.Codex);
        Assert.False(File.Exists(Codex));
        Assert.Contains(linked.Warnings, w => w.Contains("Reload the Cursor"));
        Assert.Contains(linked.Warnings, w => w.Contains("quit and reopen Claude Desktop"));
        foreach (var (path, source) in new[] { (Mcp, "cursor"), (_paths.ClaudeConfig, "claude") })
        {
            var entry = Read(path)["mcpServers"]![Name]!;
            Assert.Equal(_paths.Exe, entry["command"]!.GetValue<string>());
            Assert.Equal(new[] { "desktop-mcp", "--project", _id.ToString(), "--port", "5225", "--source", source },
                entry["args"]!.AsArray().Select(x => x!.GetValue<string>()));
        }
        var command = Assert.Single(Prompts(Hooks))!["command"]!.GetValue<string>();
        Assert.EndsWith($"AIThread.exe' desktop-prompt --project {_id} --port 5225", command);
        Assert.Contains(OperatingSystem.IsWindows() ? "AIT''s $home" : "AIT'\\''s $home", command);
        if (OperatingSystem.IsWindows()) Assert.StartsWith("& '", command);
        var rule = File.ReadAllText(Rule);
        Assert.Contains("alwaysApply: true", rule);
        Assert.Contains(Name, rule);
        Assert.Contains("ait_get_context", rule);
        Assert.Contains("ait_report_change", rule);
        Assert.Contains(".aithread/context/CONTEXT.md", rule);
        Assert.Contains(".aithread/context/report.schema.json", rule);
        Assert.Contains(".aithread/inbox/", rule);
        Assert.Empty(Save().Warnings);
        Save(false, false);
        Assert.False(File.Exists(Mcp));
        Assert.False(File.Exists(Hooks));
        Assert.False(File.Exists(Rule));
        Assert.False(File.Exists(_paths.ClaudeConfig));
    }

    [Fact]
    public void Codex_uses_the_native_host_and_restores_exact_local_settings_without_changing_login_or_provider()
    {
        const string original = "# settings\r\nmodel_provider = 'custom'\r\n[mcp_servers.work]\r\ncommand = 'my-tool'";
        _workspace.Write("repo/.codex/config.toml", original);
        var login = _workspace.Write("repo/.codex/auth.json", "user data");
        var paths = _paths with { EntryAssembly = _workspace.Write("app/Dev build.dll", "") };
        Assert.True(Save(false, false, paths: paths, codex: true).Codex);
        Assert.Empty(Save(false, false, paths: paths, codex: true).Warnings);
        Assert.True(Save(false, false, port: 6300, paths: paths, codex: true).Codex);
        var installed = File.ReadAllText(Codex);
        Assert.StartsWith(original + "\r\n", installed);
        var servers = (TomlTable)TomlSerializer.Deserialize<TomlTable>(installed)!["mcp_servers"];
        var entry = (TomlTable)servers[Name];
        Assert.Equal(paths.Exe, entry["command"]);
        Assert.Equal(new[] { paths.EntryAssembly, "desktop-mcp", "--project", _id.ToString(), "--port", "6300", "--source", "codex" },
            ((TomlArray)entry["args"]).Cast<string>());
        Assert.False(File.Exists(Mcp));
        Assert.False(File.Exists(_paths.ClaudeConfig));
        Save(false, false);
        Assert.Equal(original, File.ReadAllText(Codex));
        Assert.Equal("user data", File.ReadAllText(login));
    }

    [Fact]
    public void Codex_unlink_preserves_new_user_tables_but_refuses_edits_inside_or_extending_the_managed_table()
    {
        Assert.True(Save(false, false, codex: true).Codex);
        var installed = File.ReadAllText(Codex);
        foreach (var edited in new[] { installed.Replace("5225", "6333"), installed + "enabled = false\n" })
        {
            File.WriteAllText(Codex, edited);
            Assert.False(Save(false, false, port: 6400, codex: true).Codex);
            Assert.Contains(Save(false, false).Warnings, warning => warning.Contains("config.toml"));
            Assert.Equal(edited, File.ReadAllText(Codex));
        }
        const string other = "[mcp_servers.other]\ncommand = 'other'\n";
        File.WriteAllText(Codex, installed + other);
        Save(false, false);
        Assert.Equal(other, File.ReadAllText(Codex));
    }

    [Theory]
    [InlineData("[mcp_servers . 'NAME']\ncommand = 'other'")]
    [InlineData("mcp_servers.\"NAME\".command = 'other'")]
    [InlineData("mcp_servers = { work = { command = 'other' } }")]
    [InlineData("model = 'unfinished")]
    [InlineData("model = 'first'\nmodel = 'second'")]
    public void Codex_does_not_touch_conflicting_or_malformed_toml(string template)
    {
        var original = template.Replace("NAME", Name);
        _workspace.Write("repo/.codex/config.toml", original);
        var result = Save(false, true, codex: true);
        Assert.True(result.Claude);
        Assert.False(result.Codex);
        Assert.Contains(result.Warnings, warning => warning.Contains("config.toml"));
        Save(false, false);
        Assert.Equal(original, File.ReadAllText(Codex));
    }

    [Fact]
    public void Dotnet_development_path_and_port_can_change_without_duplicating_hooks_or_restoring_stale_rules()
    {
        const string original = "{\"version\":1, \"hooks\":{\"beforeSubmitPrompt\":[{\"command\":\"check-policy\"}]}}";
        _workspace.Write("repo/.cursor/hooks.json", original);
        Save();
        var development = _paths with
        {
            Exe = _workspace.Write("dot net/dotnet.exe", ""),
            EntryAssembly = _workspace.Write("dev build/AIThread.UI.dll", "")
        };
        var updated = Save(files: false, port: 6400, paths: development);
        Assert.True(updated.Cursor);
        Assert.True(updated.Claude);
        var args = Read(_paths.ClaudeConfig)["mcpServers"]![Name]!["args"]!;
        Assert.Equal(development.EntryAssembly, args[0]!.GetValue<string>());
        Assert.Equal("desktop-mcp", args[1]!.GetValue<string>());
        Assert.Equal("6400", args[5]!.GetValue<string>());
        var hooks = Prompts(Hooks);
        Assert.Equal(2, hooks.Count);
        Assert.Equal("check-policy", hooks[0]!["command"]!.GetValue<string>());
        Assert.EndsWith($"dotnet.exe' '{development.EntryAssembly}' desktop-prompt --project {_id} --port 6400",
            hooks[1]!["command"]!.GetValue<string>());
        Assert.DoesNotContain(".aithread/", File.ReadAllText(Rule));
        Save(false, false);
        Assert.Equal(original, File.ReadAllText(Hooks));
    }

    [Fact]
    public void Unlink_only_removes_owned_fragments_and_keeps_new_user_entries_and_other_projects()
    {
        _workspace.Write("repo/.cursor/mcp.json", "{\"mcpServers\":{\"work\":{\"command\":\"work-tool\"}},\"options\":{\"flag\":true}}");
        Save();
        var other = Guid.NewGuid();
        DesktopIntegration.Configure(other, Directory.CreateDirectory(Path.Combine(_workspace.Root, "other")).FullName,
            5300, false, true, paths: _paths);
        var config = Read(Mcp);
        config["options"]!["flag"] = false;
        File.WriteAllText(Mcp, config.ToJsonString());
        var hooks = Read(Hooks);
        hooks["hooks"]!["beforeSubmitPrompt"]!.AsArray().Insert(0, new JsonObject { ["command"] = "another-hook" });
        File.WriteAllText(Hooks, hooks.ToJsonString());
        Save(false, false);
        Assert.Null(Read(Mcp)["mcpServers"]![Name]);
        Assert.False(Read(Mcp)["options"]!["flag"]!.GetValue<bool>());
        Assert.Equal("work-tool", Read(Mcp)["mcpServers"]!["work"]!["command"]!.GetValue<string>());
        Assert.Equal("another-hook", Assert.Single(Prompts(Hooks))!["command"]!.GetValue<string>());
        Assert.Equal(1, Read(Hooks)["version"]!.GetValue<int>());
        var servers = Read(_paths.ClaudeConfig)["mcpServers"]!.AsObject();
        Assert.False(servers.ContainsKey(Name));
        Assert.True(servers.ContainsKey($"ait-{other:N}"));
    }

    [Fact]
    public void Edits_to_managed_entries_survive_both_update_and_unlink()
    {
        Save();
        var config = Read(Mcp);
        config["mcpServers"]![Name]!["disabled"] = true;
        File.WriteAllText(Mcp, config.ToJsonString());
        var hooks = Read(Hooks);
        hooks["hooks"]!["beforeSubmitPrompt"]![0]!["timeout"] = 4;
        File.WriteAllText(Hooks, hooks.ToJsonString());
        File.AppendAllText(Rule, "Custom instructions");
        var rule = File.ReadAllText(Rule);
        var update = Save(port: 6200);
        Assert.False(update.Cursor);
        Assert.Contains(update.Warnings, w => w.Contains("mcp.json"));
        var unlink = Save(false, false);
        Assert.False(unlink.Cursor);
        Assert.Contains(unlink.Warnings, w => w.Contains("ait-knowledge.mdc"));
        Assert.Contains(unlink.Warnings, w => w.Contains("hooks.json"));
        Assert.Equal(config.ToJsonString(), File.ReadAllText(Mcp));
        Assert.Equal(hooks.ToJsonString(), File.ReadAllText(Hooks));
        Assert.Equal(rule, File.ReadAllText(Rule));
    }

    [Fact]
    public void Rejects_unowned_server_collision_and_duplicate_keys_without_invoking_the_foreign_server()
    {
        var existing = $$"""{"mcpServers":{"{{Name}}":{"command":"user-tool"} } }""";
        const string duplicate = "{\"mcpServers\":{},\"mcpServers\":{}}";
        _workspace.Write("repo/.cursor/mcp.json", existing);
        _workspace.Write("profile/Claude/claude_desktop_config.json", duplicate);
        var result = Save();
        Assert.False(result.Cursor);
        Assert.False(result.Claude);
        Assert.False(File.Exists(Hooks));
        Assert.False(File.Exists(Rule));
        Save(false, false);
        Assert.Equal(existing, File.ReadAllText(Mcp));
        Assert.Equal(duplicate, File.ReadAllText(_paths.ClaudeConfig));
    }

    [Fact]
    public void Unknown_hook_schema_and_user_rules_are_preserved_without_disabling_mcp()
    {
        const string hooks = "{\"version\":2,\"hooks\":{}}";
        _workspace.Write("repo/.cursor/hooks.json", hooks);
        _workspace.Write("repo/.cursor/rules/ait-knowledge.mdc", "User rule");
        var result = Save(claude: false);
        Assert.True(result.Cursor);
        Assert.Contains(result.Warnings, w => w.Contains("hooks.json"));
        Assert.Contains(result.Warnings, w => w.Contains("ait-knowledge.mdc"));
        Save(false, false);
        Assert.Equal(hooks, File.ReadAllText(Hooks));
        Assert.Equal("User rule", File.ReadAllText(Rule));
    }

    [Fact]
    public void Does_not_create_missing_or_policy_blocked_clients_but_unlinks_after_project_disappears()
    {
        using var language = Lang.Use("en");
        var unavailable = _paths with { CursorInstalled = false, ClaudeInstalled = false };
        var skipped = Save(paths: unavailable);
        Assert.False(skipped.Cursor);
        Assert.False(skipped.Claude);
        Assert.Contains(skipped.Warnings, w => w.Contains("Claude Desktop was not found"));
        Assert.False(Directory.Exists(Path.GetDirectoryName(Mcp)));
        Assert.False(File.Exists(_paths.ClaudeConfig));
        const string original = "{\"preferences\": {\"theme\":\"dark\"}}";
        _workspace.Write("profile/Claude/claude_desktop_config.json", original);
        var blocked = unavailable with { ClaudeMcpAllowed = false };
        Assert.False(Save(paths: blocked).Claude);
        Assert.Equal(original, File.ReadAllText(_paths.ClaudeConfig));
        Assert.True(Save(paths: unavailable).Claude);
        Directory.Delete(Root);
        Save(false, false, paths: blocked);
        Assert.Equal(original, File.ReadAllText(_paths.ClaudeConfig));
        Assert.False(Directory.Exists(Root));
    }

    [Theory]
    [InlineData(".cursor")]
    [InlineData(".codex")]
    [InlineData(".agents")]
    public void Refuses_configuration_through_a_link_to_an_unrelated_directory(string clientFolder)
    {
        var elsewhere = Directory.CreateDirectory(Path.Combine(_workspace.Root, "elsewhere")).FullName;
        var link = Path.Combine(Root, clientFolder);
        try { Directory.CreateSymbolicLink(link, elsewhere); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }
        catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314) { return; }
        try
        {
            var result = Save(cursor: clientFolder == ".cursor", claude: false, codex: clientFolder == ".codex", antigravity: clientFolder == ".agents");
            Assert.False(result.Cursor || result.Codex || result.Antigravity);
            Assert.Contains(result.Warnings, warning => warning.Contains("symlink"));
            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        }
        finally { Directory.Delete(link); }
    }
}
