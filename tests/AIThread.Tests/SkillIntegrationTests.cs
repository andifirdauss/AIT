using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIThread.API.Controllers;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Implementations;
using AIThread.Service.Implementations.Cli;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.UI.Hosting;
using AIThread.UI.Hosting.Agent;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace AIThread.Tests;

// What the Claude Code plugin leans on: the gate behind its hooks and the commands an AI agent drives.
public class SkillIntegrationTests
{
    private static readonly DoctorFacts AllGood = new(true, true, true, true, true, true, true, true);

    [Fact]
    public void Agent_options_are_parsed_next_to_the_command_arguments()
    {
        var options = Cli.Options.Parse(["wait", "abc", "--timeout", "120", "--json", "--detach", "--start"]);

        Assert.Null(options.Error);
        Assert.Equal(["wait", "abc"], options.Rest);
        Assert.Equal(120, options.Timeout);
        Assert.True(options.Json);
        Assert.True(options.Detach);
        Assert.True(options.Start);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("3601")]
    [InlineData("soon")]
    public void A_timeout_outside_the_range_is_refused(string value)
    {
        using var language = Lang.Use("en");
        Assert.Contains("--timeout", Cli.Options.Parse(["--timeout", value]).Error);
    }

    [Theory]
    [InlineData(ThreadStatus.Completed, false, false, 0)]
    [InlineData(ThreadStatus.Failed, false, false, 1)]
    [InlineData(ThreadStatus.Cancelled, false, false, 1)]
    [InlineData(ThreadStatus.RolledBack, false, false, 1)]
    [InlineData(ThreadStatus.AwaitingInput, true, false, 3)]
    [InlineData(ThreadStatus.Completed, true, false, 3)]
    [InlineData(ThreadStatus.Executing, false, true, 4)]
    public void Thread_wait_exit_codes(ThreadStatus status, bool waiting, bool timedOut, int expected) =>
        Assert.Equal(expected, ThreadCommand.ExitCodeOf(status, waiting, timedOut));

    [Fact]
    public void Only_the_three_plain_answers_can_be_given_from_the_command_line()
    {
        Assert.Equal(ApprovalDecision.Once, ThreadCommand.ParseDecision("once"));
        Assert.Equal(ApprovalDecision.Always, ThreadCommand.ParseDecision("ALWAYS"));
        Assert.Equal(ApprovalDecision.Deny, ThreadCommand.ParseDecision("deny"));
        Assert.Null(ThreadCommand.ParseDecision("all"));
    }

    [Fact]
    public void Report_says_what_the_thread_waits_for_and_serializes_the_status_by_name()
    {
        var approval = new PendingApprovalDto([], "reason", true, "card", false);
        var report = ThreadCommand.ReportOf(Detail(ThreadStatus.AwaitingInput), "http://x", false, approval, false);

        Assert.Equal("waiting", report.Outcome);
        Assert.Equal("approval", report.WaitingFor);
        Assert.Contains("\"status\":\"AwaitingInput\"", AgentOutput.Serialize(report));

        Assert.Equal("question", ThreadCommand.ReportOf(Detail(ThreadStatus.AwaitingInput), "http://x", false, null, true).WaitingFor);
        Assert.Equal("running", ThreadCommand.ReportOf(Detail(ThreadStatus.Executing), "http://x", true, null, false).Outcome);
        Assert.Equal("completed", ThreadCommand.ReportOf(Detail(ThreadStatus.Completed), "http://x", false, null, false).Outcome);
        Assert.Equal("failed", ThreadCommand.ReportOf(Detail(ThreadStatus.Failed), "http://x", false, null, false).Outcome);
    }

    [Fact]
    public void Doctor_names_one_next_step_in_dependency_order()
    {
        Assert.Empty(DoctorCommand.FixesFor(AllGood));
        Assert.Equal("install-localdb", OnlyFix(new DoctorFacts(true, false, false, false, false, false, false, false)));
        Assert.Equal("start-server", OnlyFix(new DoctorFacts(false, false, false, false, false, false, true, false)));
        Assert.Equal("database", OnlyFix(AllGood with { SystemReady = false, NodesReady = false }));
        Assert.Equal("setup-nodes", OnlyFix(AllGood with { NodesReady = false, ProjectRegistered = false }));
        Assert.Equal("no-model", OnlyFix(AllGood with { NodesReady = false, EngineInstalled = false }));
        Assert.Equal("router", OnlyFix(AllGood with { RouterReady = false, ProjectRegistered = false }));
        Assert.Equal("register-project", OnlyFix(AllGood with { ProjectRegistered = false }));
    }

    [Fact]
    public void Setup_auto_picks_the_first_installed_cli_that_has_known_models()
    {
        static CliBackendStatusDto Engine(string tool, bool installed = true) => new(tool, tool, installed, null, null, null);

        Assert.Equal(new SetupPresetRequest("cli:claude:opus", "cli:claude:haiku"), SetupAutoCommand.PickPreset([Engine("codex"), Engine("claude")]));
        Assert.Equal(new SetupPresetRequest("cli:gemini:pro", "cli:gemini:flash"), SetupAutoCommand.PickPreset([Engine("claude", false), Engine("gemini")]));
        Assert.Equal(new SetupPresetRequest("cli:codex", null), SetupAutoCommand.PickPreset([Engine("codex")]));
        Assert.Null(SetupAutoCommand.PickPreset([Engine("agy"), Engine("claude", false)]));
    }

    [Fact]
    public void Turning_the_plugin_on_clears_the_refusal_and_every_entry_around_the_folder()
    {
        var settings = new SkillSettings { Declined = true };
        settings.Disable(@"C:\work\app");
        settings.Disable(@"C:\work\app\web");
        settings.Disable(@"C:\work\other");

        Assert.Equal(2, settings.DisabledRoots.Count);
        Assert.True(settings.IsDisabled(@"C:\WORK\app\src"));
        Assert.False(settings.IsDisabled(@"C:\work\app2"));

        settings.Enable(@"C:\work\app\web");

        Assert.False(settings.Declined);
        Assert.Equal([@"C:\work\other"], settings.DisabledRoots);
    }

    [Fact]
    public void Delegation_requires_explicit_opt_in_and_preserves_legacy_project_exclusions()
    {
        using var workspace = new TempWorkspace();
        const string legacy = """{"declined":false,"disabledRoots":["C:/work/other"]}""";
        var skillFile = workspace.Write("skill.json", legacy);
        ICliDelegationSettings settings = new CliDelegationSettings(workspace.Root);

        Assert.False(settings.IsEnabled());
        settings.SetEnabled(true);
        Assert.True(new CliDelegationSettings(workspace.Root).IsEnabled());
        Assert.Equal(legacy, File.ReadAllText(skillFile));

        settings.SetEnabled(false);
        Assert.False(new CliDelegationSettings(workspace.Root).IsEnabled());
        workspace.Write("cli-delegation.json", "\"true\"");
        Assert.False(settings.IsEnabled());
    }

    [Fact]
    public async Task Gate_follows_the_folder_and_the_pipeline()
    {
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: _ => { });
        var gate = harness.Service<ISkillGateService>();
        using var workspace = new TempWorkspace();
        var project = Path.Combine(workspace.Root, "shop");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        await File.WriteAllTextAsync(Path.Combine(project, "package.json"), "{}");
        var plain = Path.Combine(workspace.Root, "notes");
        Directory.CreateDirectory(plain);

        Assert.Equal(SkillGateState.NotAProject, (await gate.GetAsync(plain)).State);
        Assert.Equal(SkillGateState.SetupIncomplete, (await gate.GetAsync(project)).State);

        foreach (var role in new[] { NodeRole.Planner, NodeRole.Executor, NodeRole.Wrapper }) await harness.AddNodeAsync(role, "model");

        var unknown = await gate.GetAsync(Path.Combine(project, "src"));
        Assert.Equal(SkillGateState.ProjectNotRegistered, unknown.State);
        Assert.Equal("shop", unknown.ProjectName);

        await harness.Service<IProjectService>().RegisterAsync(project);
        var ready = await gate.GetAsync(Path.Combine(project, "src", "not-created-yet"));
        Assert.Equal(SkillGateState.Ready, ready.State);
        Assert.Equal(project, ready.ProjectRoot, ignoreCase: true);

        ICliDelegationSettings delegation = new CliDelegationSettings(workspace.Root);
        var controller = new SkillGateController(gate, delegation);
        var cwd = Path.Combine(project, "src");
        var off = (await controller.Gate(cwd, default)).Value?.Data;
        Assert.Equal(new SkillGateDto(SkillGateState.NotAProject, null, null), off);

        controller.SetDelegation(new(true));
        Assert.Equal(ready, (await controller.Gate(cwd, default)).Value?.Data);

        controller.SetDelegation(new(false));
        Assert.Equal(off, (await controller.Gate(cwd, default)).Value?.Data);
    }

    [Theory]
    [InlineData("codex", ".codex/hooks.json", "UserPromptSubmit", "PreToolUse", "^apply_patch$", ".agents/skills")]
    [InlineData("gemini", ".gemini/settings.json", "BeforeAgent", "BeforeTool", "write_file|replace", ".agents/skills")]
    [InlineData("qwen", ".qwen/settings.json", "UserPromptSubmit", "PreToolUse", "write_file|edit", ".qwen/skills")]
    public void Hooks_join_the_developers_own_and_leave_with_only_ours_gone(string cli, string config, string promptEvent, string editEvent, string matcher, string skills)
    {
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => null);
        var path = Path.Combine(workspace.Root, config);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var own = $$$"""{"model":"x","hooks":{"{{{editEvent}}}":[{"matcher":"mine","hooks":[{"type":"command","command":"mine.sh"}]}]}}""";
        File.WriteAllText(path, own);

        installer.Install(cli);
        installer.Install(cli);

        var root = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("x", root["model"]!.GetValue<string>());
        Assert.Single(root["hooks"]![promptEvent]!.AsArray());
        var edits = root["hooks"]![editEvent]!.AsArray();
        Assert.Equal(["mine", matcher], edits.Select(g => g!["matcher"]!.GetValue<string>()));
        Assert.Contains("AIThread/agent/gate.mjs", edits[1]!["hooks"]![0]!["command"]!.GetValue<string>());
        Assert.True(File.Exists(installer.GatePath));
        Assert.True(File.Exists(path + ".aithread-backup"));
        var skill = File.ReadAllText(Path.Combine(workspace.Root, skills, "aithread-orchestrator", "SKILL.md"));
        Assert.DoesNotContain("CLAUDE_SKILL_DIR", skill);
        Assert.Contains("AIThread/agent/gate.mjs", skill);

        installer.Uninstall(cli);

        var after = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Null(after["hooks"]![promptEvent]);
        Assert.Equal("mine", Assert.Single(after["hooks"]![editEvent]!.AsArray())!["matcher"]!.GetValue<string>());
        Assert.False(Directory.Exists(Path.Combine(workspace.Root, skills, "aithread-orchestrator")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Uninstall_does_not_leave_a_backup_of_a_config_with_or_without_an_AIT_hook(bool installed)
    {
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => null);
        var config = Path.Combine(workspace.Root, ".gemini", "settings.json");
        const string unrelated = "{ \"hooks\": { \"BeforeAgent\": [] }, \"model\": \"my-model\" }";
        if (installed) installer.Install("gemini");
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config, unrelated);
        }

        installer.Uninstall("gemini");

        Assert.False(File.Exists(config + ".aithread-backup"));
        if (installed) Assert.Null(JsonNode.Parse(File.ReadAllText(config))!["hooks"]);
        else Assert.Equal(unrelated, File.ReadAllText(config));
    }

    [Theory]
    [InlineData("opencode", ".config/opencode/plugins/aithread.js")]
    [InlineData("omp", ".omp/agent/extensions/aithread.ts")]
    public void In_process_clis_get_a_plugin_file_that_names_the_gate(string cli, string plugin)
    {
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => "1.2.27");
        var path = Path.Combine(workspace.Root, plugin);

        installer.Install(cli);

        var text = File.ReadAllText(path);
        Assert.DoesNotContain("__AIT_GATE__", text);
        Assert.Contains(JsonSerializer.Serialize(installer.GatePath), text);

        installer.Uninstall(cli);
        installer.Uninstall(cli);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void The_shared_skill_stays_until_the_last_cli_using_it_is_removed()
    {
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => "1.2.27");
        var skill = Path.Combine(workspace.Root, ".agents", "skills", "aithread-orchestrator");
        installer.Install("codex");
        installer.Install("opencode");

        installer.Uninstall("codex");
        Assert.True(Directory.Exists(skill));

        installer.Uninstall("opencode");
        Assert.False(Directory.Exists(skill));
    }

    [Fact]
    public void A_config_file_with_comments_is_refused_and_left_alone()
    {
        using var workspace = new TempWorkspace();
        var path = Path.Combine(workspace.Root, ".qwen", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string commented = "{ // mine\n \"a\": 1 }";
        File.WriteAllText(path, commented);

        Assert.Throws<AppValidationException>(() => AdapterInstaller(workspace.Root, () => null).Install("qwen"));

        Assert.Equal(commented, File.ReadAllText(path));
    }

    [Fact]
    public void OpenCode_upgrade_and_downgrade_keep_one_server_plugin_and_remove_only_the_owned_companion()
    {
        using var workspace = new TempWorkspace();
        string? version = "1.2.27";
        var installer = AdapterInstaller(workspace.Root, () => version);
        var plugins = Path.Combine(workspace.Root, ".config", "opencode", "plugins");
        var server = Path.Combine(plugins, "aithread.js");
        var companion = Path.Combine(plugins, "aithread-tui", "tui.js");
        var unrelated = Path.Combine(plugins, "aithread-tui", "my-file.txt");
        var progress = Path.Combine(plugins, "aithread-tui", "aithread-progress.mjs");
        var bridge = Path.Combine(plugins, "aithread-tui", "opencode-progress.mjs");

        installer.Install("opencode");
        version = "opencode v2.4.6";
        installer.Install("opencode");
        Assert.Equal([server], Directory.GetFiles(plugins));
        Assert.True(File.Exists(companion));
        Assert.True(File.Exists(progress));
        Assert.True(File.Exists(bridge));
        File.WriteAllText(unrelated, "mine");

        version = null;
        installer.Install("opencode");
        Assert.True(File.Exists(companion));

        version = "1.2.27";
        installer.Install("opencode");
        Assert.False(File.Exists(companion));
        Assert.False(File.Exists(progress));
        Assert.False(File.Exists(bridge));
        Assert.Equal("mine", File.ReadAllText(unrelated));
        Assert.True(File.Exists(server));

        version = "2.4.6";
        installer.Install("opencode");
        installer.Uninstall("opencode");
        Assert.False(File.Exists(server));
        Assert.False(File.Exists(companion));
        Assert.False(File.Exists(progress));
        Assert.False(File.Exists(bridge));
        Assert.Equal("mine", File.ReadAllText(unrelated));
    }

    [Fact]
    public void Omp_upgrade_removes_the_legacy_gate_without_leaving_a_duplicate_hook()
    {
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => null);
        var agent = Path.Combine(workspace.Root, ".omp", "agent");
        var legacy = Path.Combine(agent, "hooks", "pre", "aithread.ts");
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        File.WriteAllText(legacy, "old gate");

        Assert.Equal("legacy", installer.RefreshAdapters().Single(x => x.Cli == "omp").State);
        Assert.Throws<AppValidationException>(() => installer.Install("omp"));
        Assert.Equal("old gate", File.ReadAllText(legacy));
        installer.Repair("omp");

        Assert.False(File.Exists(legacy));
        Assert.True(File.Exists(Path.Combine(agent, "extensions", "aithread.ts")));
        var helper = Path.Combine(agent, "extensions", "aithread-progress.mjs");
        Assert.True(File.Exists(helper));
        installer.Uninstall("omp");
        Assert.False(File.Exists(helper));
    }

    [Fact]
    public void Refresh_never_installs_from_an_empty_profile_or_a_deleted_entrypoint()
    {
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => throw new InvalidOperationException());
        workspace.Write(".omp/agent/models.yml", "my provider");
        workspace.Write(".config/opencode/opencode.json", "my port");
        Assert.All(installer.RefreshAdapters(), s => Assert.Equal("absent", s.State));
        Assert.False(File.Exists(installer.GatePath));

        installer.Install("omp");
        var entry = Path.Combine(workspace.Root, ".omp/agent/extensions/aithread.ts");
        File.Delete(entry);
        Assert.All(installer.RefreshAdapters(), s => Assert.Equal("absent", s.State));
        Assert.False(File.Exists(entry));
        Assert.Equal("my provider", File.ReadAllText(Path.Combine(workspace.Root, ".omp/agent/models.yml")));
        Assert.Equal("my port", File.ReadAllText(Path.Combine(workspace.Root, ".config/opencode/opencode.json")));
    }

    [Theory]
    [InlineData("omp", ".omp/agent/extensions/aithread-progress.mjs")]
    [InlineData("opencode", ".config/opencode/plugins/aithread-tui/tui.js")]
    public void Upgrade_replaces_only_verified_older_bytes_once_and_manual_rollback_survives_restart(string cli, string file)
    {
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => "2.4.6");
        installer.Install(cli);
        var path = Path.Combine(workspace.Root, file);
        var latest = File.ReadAllBytes(path);
        var receipt = PreviousRelease(workspace, path, cli == "omp" ? "progress" : "tui");
        var other = workspace.Write(".config/opencode/plugins/aithread-tui/extra.js", "my plugin");

        Assert.Equal("outdated", installer.InspectAdapters().Single(x => x.Cli == cli).State);
        Assert.Equal("previous release", File.ReadAllText(path));
        var update = installer.RefreshAdapters().Single(x => x.Cli == cli);
        Assert.Equal("updated", update.State);
        Assert.True(File.Exists(update.Backup));
        Assert.Equal($"aithread skill rollback {cli}", update.RollbackCommand);
        Assert.Equal(latest, File.ReadAllBytes(path));
        var timestamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, timestamp);
        File.SetLastWriteTimeUtc(receipt, timestamp);
        Assert.Equal("current", installer.RefreshAdapters().Single(x => x.Cli == cli).State);
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(path));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(receipt));

        installer.Rollback(cli);
        Assert.Equal("paused", AdapterInstaller(workspace.Root, () => "2.4.6").RefreshAdapters().Single(x => x.Cli == cli).State);
        Assert.Equal("previous release", File.ReadAllText(path));
        Assert.Equal("my plugin", File.ReadAllText(other));
        installer.Install(cli);
        Assert.Equal(latest, File.ReadAllBytes(path));
    }

    [Fact]
    public void Legacy_files_are_adopted_only_on_exact_match_and_edits_need_explicit_repair()
    {
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => "2.4.6");
        installer.Install("omp");
        var metadata = Assert.Single(Directory.GetFiles(workspace.Root, "installed.json", SearchOption.AllDirectories));
        File.Delete(metadata);
        Assert.Equal("untracked", installer.InspectAdapters().Single(s => s.Cli == "omp").State);
        Assert.False(File.Exists(metadata));
        installer.RefreshAdapters();
        Assert.True(File.Exists(metadata));
        var helper = workspace.Write(".omp/agent/extensions/aithread-progress.mjs", "personal settings");
        Assert.Equal("modified", installer.RefreshAdapters().Single(s => s.Cli == "omp").State);
        Assert.Throws<AppValidationException>(() => installer.Install("omp"));
        Assert.Throws<AppValidationException>(() => installer.Uninstall("omp"));
        File.Delete(metadata);
        var status = installer.RefreshAdapters().Single(s => s.Cli == "omp");
        Assert.Equal("legacy", status.State);
        Assert.Contains("skill repair omp", status.Message);
        Assert.Equal("personal settings", File.ReadAllText(helper));
        installer.Repair("omp");
        Assert.NotEqual("personal settings", File.ReadAllText(helper));
        installer.Rollback("omp");
        Assert.Equal("personal settings", File.ReadAllText(helper));
    }

    [Fact]
    public void Unknown_receipt_and_tampered_backup_are_not_trusted()
    {
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => "2.4.6");
        installer.Install("omp");
        var metadata = Assert.Single(Directory.GetFiles(workspace.Root, "installed.json", SearchOption.AllDirectories));
        File.WriteAllText(metadata, "{broken");
        var path = workspace.Write(".omp/agent/extensions/aithread.ts", "custom extension");
        Assert.Equal("unrecognized", installer.RefreshAdapters().Single(s => s.Cli == "omp").State);
        Assert.Equal("custom extension", File.ReadAllText(path));
        installer.Repair("omp");
        var installed = File.ReadAllBytes(path);
        var backup = installer.InspectAdapters().Single(s => s.Cli == "omp").Backup;
        File.WriteAllText(backup!, "{}");
        Assert.Equal("backup-error", installer.InspectAdapters().Single(s => s.Cli == "omp").State);
        Assert.Throws<AppValidationException>(() => installer.Rollback("omp"));
        Assert.Equal(installed, File.ReadAllBytes(path));
    }

    [Fact]
    public void OpenCode_requires_a_supported_major_for_auto_update_and_preserves_unrelated_plugins_on_downgrade()
    {
        using var workspace = new TempWorkspace();
        string? version = "2.4.6";
        var installer = AdapterInstaller(workspace.Root, () => version);
        installer.Install("opencode");
        var tui = Path.Combine(workspace.Root, ".config/opencode/plugins/aithread-tui/tui.js");
        PreviousRelease(workspace, tui, "tui");
        var other = workspace.Write(".config/opencode/plugins/aithread-tui/other.js", "mine");
        foreach (var incompatible in new[] { null, "3.0.0" })
        {
            version = incompatible;
            Assert.Equal("incompatible", installer.RefreshAdapters().Single(s => s.Cli == "opencode").State);
            Assert.Equal("previous release", File.ReadAllText(tui));
        }
        version = "opencode v1.2.27";
        var status = installer.RefreshAdapters().Single(s => s.Cli == "opencode");
        Assert.Equal("updated", status.State);
        Assert.Equal("v1", status.Variant);
        Assert.False(File.Exists(tui));
        Assert.Equal("mine", File.ReadAllText(other));
        installer.Rollback("opencode");
        Assert.Equal("previous release", File.ReadAllText(tui));
    }

    [Fact]
    public void Busy_installer_or_failed_metadata_commit_keeps_the_previous_bundle_intact()
    {
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => "2.4.6");
        installer.Install("omp");
        var helper = Path.Combine(workspace.Root, ".omp/agent/extensions/aithread-progress.mjs");
        var path = PreviousRelease(workspace, helper, "progress");
        var receipt = File.ReadAllBytes(path);
        using (File.Open(Path.Combine(workspace.Root, "AIThread/agent/install.lock"), FileMode.Open, FileAccess.Write, FileShare.None))
            Assert.Equal("error", installer.RefreshAdapters().Single(x => x.Cli == "omp").State);
        Assert.Equal("previous release", File.ReadAllText(helper));
        // A Windows reader that does not share Delete lets validation finish, but prevents the final atomic replacement.
        if (OperatingSystem.IsWindows())
        {
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Equal("error", installer.RefreshAdapters().Single(x => x.Cli == "omp").State);
            Assert.Equal(receipt, File.ReadAllBytes(path));
            Assert.Equal("previous release", File.ReadAllText(helper));
        }
        Assert.Equal("updated", installer.RefreshAdapters().Single(x => x.Cli == "omp").State);
    }

    [Theory]
    [InlineData("omp", "19.8.14", "omp", false)]
    [InlineData("omp", "19.8.14", "omp", true)]
    [InlineData("opencode", "2.4.6", "v2", false)]
    [InlineData("opencode", "2.4.6", "v2", true)]
    [InlineData("opencode", "1.2.27", "v1", false)]
    public async Task Full_AIT_installs_the_matching_adapter_and_reactivation_keeps_preferences(string cli, string version, string variant, bool delegateEdits)
    {
        using var language = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        using var workspace = new TempWorkspace();
        var root = workspace.Root;
        var home = Path.Combine(root, "AIThread");
        var delegation = new CliDelegationSettings(home);
        delegation.SetEnabled(delegateEdits);
        const string settings = """{"declined":true,"disabledRoots":["C:/work/private"]}""";
        var exclusions = workspace.Write("AIThread/skill.json", settings);
        var config = cli == "omp" ? ".omp/agent/models.yml" : ".config/opencode/opencode.json";
        var original = cli == "omp" ? "providers:\n  personal:\n    api: openai-completions\n" : "{\"provider\":{\"personal\":{}}}";
        var path = workspace.Write(config, original);
        var installer = new SkillInstaller(root, home, () => version, Path.Combine(root, ".config/opencode"), () => version);
        var (api, id) = FullController(h, cli, path, installer);
        var request = new CliToggleRequest(CliScope.Global, null, true, "http://localhost:5225");
        async Task<CliStatusDto> Toggle(bool enabled) => (await api.Toggle(id, request with { Enabled = enabled }, default)).Value!.Data!;
        var plugin = Path.Combine(root, cli == "omp" ? ".omp/agent/extensions/aithread.ts" : ".config/opencode/plugins/aithread.js");
        var progress = Path.Combine(root, cli == "omp" ? ".omp/agent/extensions/aithread-progress.mjs" : ".config/opencode/plugins/aithread-tui/aithread-progress.mjs");
        var first = await Toggle(true);
        Assert.True(first.Enabled);
        Assert.Equal("installed", first.Adapter!.State);
        Assert.Equal(variant, first.Adapter.Variant);
        Assert.Contains("Reopen", first.Adapter.Message);
        Assert.Contains("personal", File.ReadAllText(path));
        Assert.Equal(original, File.ReadAllText(path + ".aithread-backup"));
        Assert.True(File.Exists(installer.GatePath));
        Assert.Equal(variant != "v1", File.Exists(progress));
        if (cli == "opencode") Assert.Equal(variant == "v2", File.Exists(Path.Combine(root, ".config/opencode/plugins/aithread-tui/tui.js")));
        var published = File.ReadAllBytes(plugin);
        var firstConfig = File.ReadAllText(path);
        Assert.Equal("current", (await Toggle(true)).Adapter!.State);
        Assert.Equal(firstConfig, File.ReadAllText(path));
        Assert.False((await Toggle(false)).Enabled);
        Assert.Equal(published, File.ReadAllBytes(plugin));
        PreviousRelease(workspace, plugin, "entry");
        var upgraded = await Toggle(true);
        Assert.Equal("updated", upgraded.Adapter!.State);
        Assert.Equal(published, File.ReadAllBytes(plugin));
        Assert.True(File.Exists(installer.InspectAdapters().Single(a => a.Cli == cli).Backup));
        File.Delete(plugin);
        Assert.Equal("installed", (await Toggle(true)).Adapter!.State);
        Assert.Equal(published, File.ReadAllBytes(plugin));
        File.WriteAllText(plugin, "// customized by developer");
        var result = await Toggle(true);
        Assert.True(result.Enabled);
        Assert.Equal("modified", result.Adapter!.State);
        Assert.False(result.Adapter.Ready);
        Assert.Contains($"skill repair {cli}", result.Adapter.Message);
        var status = await api.Status(id, CliScope.Global, null, request.ProxyBaseUrl, default);
        Assert.Equal("modified", status.Value!.Data!.Adapter!.State);
        Assert.Equal("// customized by developer", File.ReadAllText(plugin));
        Assert.Equal(original, File.ReadAllText(path + ".aithread-backup"));
        Assert.Equal(delegateEdits, new CliDelegationSettings(home).IsEnabled());
        Assert.Equal(settings, File.ReadAllText(exclusions));
    }

    [Theory]
    [InlineData("opencode", "3.0.0")]
    [InlineData("omp", "18.0.0")]
    [InlineData("omp", null)]
    public async Task Full_AIT_keeps_the_provider_without_guessing_an_unsupported_plugin(string cli, string? version)
    {
        using var workspace = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var root = workspace.Root;
        var installer = new SkillInstaller(root, Path.Combine(root, "AIThread"), () => version, Path.Combine(root, "opencode"), () => version);
        var (api, id) = FullController(h, cli, Path.Combine(root, cli == "omp" ? "models.yml" : "opencode.json"), installer);
        var request = new CliToggleRequest(CliScope.Global, null, true, "http://localhost:5225");
        var response = (await api.Toggle(id, request, default)).Value!.Data!;
        Assert.True(response.Enabled);
        Assert.Equal("incompatible", response.Adapter!.State);
        Assert.False(File.Exists(installer.GatePath));
        Assert.False(File.Exists(Path.Combine(root, "AIThread", "cli-delegation.json")));
    }

    [Theory]
    [InlineData("omp")]
    [InlineData("opencode")]
    public async Task Provider_conflict_or_foreign_origin_never_installs_a_plugin(string cli)
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        using var workspace = new TempWorkspace();
        var installer = AdapterInstaller(workspace.Root, () => "2.4.6");
        var original = cli == "omp" ? "providers:\n  AIT:\n    api: personal\n" : "{\"provider\":{\"aithread\":{\"name\":\"personal\"}}}";
        var file = workspace.Write(cli == "omp" ? "models.yml" : "opencode.json", original);
        var (api, id) = FullController(h, cli, file, installer);
        var request = new CliToggleRequest(CliScope.Global, null, true, "http://localhost:5225");
        api.Request.Headers.Origin = "https://unrelated.example";
        Assert.Equal(403, Assert.IsType<ObjectResult>((await api.Toggle(id, request, default)).Result).StatusCode);
        api.Request.Headers.Remove("Origin");
        await Assert.ThrowsAsync<AppValidationException>(() => api.Toggle(id, request, default));
        Assert.Equal(original, File.ReadAllText(file));
        Assert.False(File.Exists(installer.GatePath));
    }

    private static (CliIntegrationsController Controller, string Id) FullController(OrchestrationHarness h, string cli, string path, SkillInstaller installer)
    {
        var settings = new CliTestSettings(null);
        ICliIntegration provider = cli == "omp" ? new OhMyPiProviderIntegration(settings, path) : new OpenCodeIntegration(settings, path);
        var http = new DefaultHttpContext { RequestServices = h.Services };
        http.Request.Scheme = "http";
        http.Request.Host = new HostString("localhost", 5225);
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        return (new CliIntegrationsController([provider], h.Service<IActivityLogService>(), installer)
            { ControllerContext = new ControllerContext { HttpContext = http } }, provider.Info.Id);
    }

    private static string PreviousRelease(TempWorkspace workspace, string path, string role)
    {
        // Model an earlier AIT build that shipped different bytes, not a post-install user edit.
        var metadata = Assert.Single(Directory.GetFiles(workspace.Root, "installed.json", SearchOption.AllDirectories));
        var receipt = JsonNode.Parse(File.ReadAllBytes(metadata))!;
        File.WriteAllText(path, "previous release");
        receipt["Version"] = "1.0.0.0";
        receipt["Hashes"]![role] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        File.WriteAllText(metadata, receipt.ToJsonString());
        return metadata;
    }

    private static SkillInstaller AdapterInstaller(string home, Func<string?> openCodeVersion) =>
        new(home, Path.Combine(home, "AIThread"), openCodeVersion, Path.Combine(home, ".config", "opencode"), () => "19.8.14");

    private static string OnlyFix(DoctorFacts facts) => Assert.Single(DoctorCommand.FixesFor(facts)).Id;

    private static ThreadDetailDto Detail(ThreadStatus status) => new(
        new ThreadSummaryDto(Guid.NewGuid(), null, null, ThreadSource.Dashboard, "chat:1", "prompt", status, null, 0, 0, 0, null, null, null, 0, DateTime.UtcNow, null),
        null, "answer", null, null, null, 0, 0, 0, 0, null, null, null, []);
}
