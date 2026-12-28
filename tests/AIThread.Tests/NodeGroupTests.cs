using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;

namespace AIThread.Tests;

public class NodeGroupTests
{
    [Fact]
    public async Task Switching_groups_reorders_shared_executors_without_overwriting_manual_settings()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var shared = await harness.AddNodeAsync(NodeRole.Executor, "shared", priority: 80, isActive: false);
        var second = await harness.AddNodeAsync(NodeRole.Executor, "second", priority: 50, isActive: false);
        var manual = await harness.AddNodeAsync(NodeRole.Executor, "manual", priority: 1);
        var pipeline = await PipelineAsync(harness);
        var first = await nodes.CreateGroupAsync(pipeline with { Members = [.. pipeline.Members, new(shared.Id, 20), new(second.Id, 10)] });
        var next = await nodes.CreateGroupAsync(pipeline with { Name = "Next", Members = [.. pipeline.Members, new(shared.Id, 5), new(second.Id, 10)] });

        async Task CheckExecutors(params (Guid Id, int Priority)[] expected) =>
            Assert.Equal(expected, (await nodes.GetActiveAsync(NodeRole.Executor)).Select(n => (n.Id, n.Priority)));

        await CheckExecutors((manual.Id, 1));
        await nodes.SelectGroupAsync(first.Id);
        await CheckExecutors((second.Id, 10), (shared.Id, 20));
        Assert.Equal(2, (await nodes.GetPipelineStatusAsync()).ExecutorCount);
        var member = Assert.Single(await nodes.GetAllAsync(), n => n.Id == shared.Id);
        Assert.True(member.IsActive);
        Assert.False(member.ManualIsActive);
        Assert.Equal(80, member.ManualPriority);
        Assert.False((await nodes.GetNodeAsync(manual.Id))!.IsActive);

        await nodes.SelectGroupAsync(next.Id);
        await CheckExecutors((shared.Id, 5), (second.Id, 10));
        await nodes.UpdateGroupAsync(next.Id, pipeline with { Name = next.Name, Members = [.. pipeline.Members, new(shared.Id, 17)] });
        await CheckExecutors((shared.Id, 17));
        await nodes.SelectGroupAsync(null);
        await CheckExecutors((manual.Id, 1));
        Assert.Equal(80, (await nodes.GetNodeAsync(shared.Id))!.Priority);
        Assert.DoesNotContain(await nodes.GetGroupsAsync(), g => g.IsActive);
    }

    [Fact]
    public async Task Role_prompts_keep_personal_skills_first_and_only_inherit_distinct_skills_of_the_selected_group()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var ids = await SkillsAsync(harness, "personal", "overlap", "first", "second", "edited");
        var executor = await nodes.CreateAsync(Executor([ids[0], ids[1]]));
        var pipeline = await PipelineAsync(harness, executor.Id);
        var first = await nodes.CreateGroupAsync(pipeline with { Notes = "Private group notes", SkillIds = [ids[2], ids[1], ids[2]] });
        var second = await nodes.CreateGroupAsync(pipeline with { Name = "Next", SkillIds = [ids[3]] });
        var prompts = harness.Service<INodePromptBuilder>();
        Task<string> Prompt(AiNode node) => prompts.BuildAsync(AgentPrompts.Executor, node, default);

        await nodes.SelectGroupAsync(first.Id);
        var snapshot = Assert.Single(await nodes.GetActiveAsync(NodeRole.Executor));
        var prompt = await Prompt(snapshot);
        Assert.DoesNotContain("Private group notes", prompt);
        AssertSkills(prompt, "personal", "overlap", "first");
        var listed = Assert.Single(await nodes.GetAllAsync(), n => n.Id == executor.Id);
        Assert.Equal([ids[0], ids[1]], listed.Skills!.Select(s => s.Id));
        Assert.Equal(ids[2], Assert.Single(listed.GroupSkills!).Id);

        await nodes.UpdateAsync(executor.Id, Executor([ids[4]]));
        AssertSkills(await Prompt((await nodes.GetNodeAsync(executor.Id))!), "edited", "first", "overlap");
        await nodes.SelectGroupAsync(second.Id);
        AssertSkills(await Prompt((await nodes.GetNodeAsync(executor.Id))!), "edited", "second");
        AssertSkills(await Prompt(snapshot), "personal", "overlap", "first");
        await nodes.SelectGroupAsync(null);
        AssertSkills(await Prompt(Assert.Single(await nodes.GetActiveAsync(NodeRole.Executor))), "edited");
    }

    [Fact]
    public async Task Group_enables_delegated_tools_but_does_not_send_group_skills_to_an_explicit_outside_fallback()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var backup = await harness.AddNodeAsync(NodeRole.Planner, "backup", isActive: false);
        var planner = await harness.AddNodeAsync(NodeRole.Planner, "primary", isActive: false, fallbackNodeId: backup.Id);
        var scout = await harness.AddNodeAsync(NodeRole.ToolsNode, "scout", isActive: false);
        await ToolsNodeTests.DelegateAsync(harness, planner.Id, scout.Id, PlannerTools.ReadFile);
        var executor = await harness.AddNodeAsync(NodeRole.Executor, "executor");
        var wrapper = await harness.AddNodeAsync(NodeRole.Wrapper, "wrapper");
        var group = await harness.Nodes.CreateGroupAsync(new("Delegated", null,
            [new(planner.Id, 1), new(executor.Id, 1), new(wrapper.Id, 1), new(scout.Id, 1)], await SkillsAsync(harness, "team")));
        await harness.Nodes.SelectGroupAsync(group.Id);
        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.Investigate, new { question = "Which files are present?" }))
            .On(ScriptedAgent.ToolsNode, router.Tool(PlannerTools.ReportFindings, new { findings = "No files." }))
            .On(ScriptedAgent.Planner, _ => throw new NineRouterException("Overloaded", 529))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Files", Answer = "No files." }));

        var (result, _) = await harness.RunAsync("Which files are present?");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        var calls = router.CallsTo(ScriptedAgent.Planner);
        Assert.Equal(["primary", "primary", "backup"], calls.Select(c => c.Model));
        AssertSkills(calls[0].System, "team");
        AssertSkills(Assert.Single(router.CallsTo(ScriptedAgent.ToolsNode)).System, "team");
        AssertSkills(calls[^1].System);
    }

    [Fact]
    public async Task Deleting_a_source_detaches_its_group_skills_without_losing_other_sources_or_members()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var executor = await harness.AddNodeAsync(NodeRole.Executor, "executor");
        var removed = await SkillsAsync(harness, "removed");
        var kept = await SkillsAsync(harness, "kept");
        var pipeline = await PipelineAsync(harness, executor.Id);
        var group = await nodes.CreateGroupAsync(pipeline with { SkillIds = [.. removed, .. kept] });
        await nodes.SelectGroupAsync(group.Id);
        var skills = harness.Service<ISkillService>();
        var source = Assert.Single(await skills.GetSourcesAsync(), s => s.Name == "removed");
        Assert.True(await skills.DeleteSourceAsync(source.Id));

        var active = Assert.Single(await nodes.GetGroupsAsync());
        Assert.True(active.IsActive);
        Assert.Equal(kept[0], Assert.Single(active.Skills).Id);
        Assert.Equal(kept[0], Assert.Single(Assert.Single(await nodes.GetActiveAsync(NodeRole.Executor)).Skills).SkillId);
    }

    [Fact]
    public async Task Skill_limit_counts_unique_skills_per_member_and_is_rechecked_on_activation_and_personal_edits()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var ids = await SkillsAsync(harness, Enumerable.Range(1, 11).Select(i => $"rule-{i}").ToArray());
        var executor = await nodes.CreateAsync(Executor(ids[..9]));
        var pipeline = await PipelineAsync(harness, executor.Id);
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.CreateGroupAsync(pipeline with { SkillIds = ids[9..] }));
        var group = await nodes.CreateGroupAsync(pipeline with { SkillIds = [ids[0], ids[9]] });
        await nodes.SelectGroupAsync(group.Id);
        var tenPersonal = Executor([.. ids[..9], ids[10]]);
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.UpdateAsync(executor.Id, tenPersonal));
        Assert.Equal(ids[..9], (await nodes.GetAsync(executor.Id))!.Skills!.Select(s => s.Id));

        await nodes.SelectGroupAsync(null);
        await nodes.UpdateAsync(executor.Id, tenPersonal);
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.SelectGroupAsync(group.Id));
        Assert.False(Assert.Single(await nodes.GetGroupsAsync()).IsActive);
    }

    [Fact]
    public async Task Invalid_drafts_and_duplicate_names_are_rejected_without_partial_saves()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var node = await harness.AddNodeAsync(NodeRole.Executor, "executor");
        var draft = new SaveNodeGroupRequest("Draft", null, [new(node.Id, 1)], []);
        var saved = await nodes.CreateGroupAsync(draft);
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.CreateGroupAsync(draft with { Name = "  DRAFT " }));
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.UpdateGroupAsync(saved.Id, draft with { Members = [] }));
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.UpdateGroupAsync(saved.Id, draft with { Members = [new(node.Id, 2), new(node.Id, 1)] }));
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.UpdateGroupAsync(saved.Id, draft with { Members = [.. draft.Members, new(Guid.NewGuid(), 2)] }));
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.UpdateGroupAsync(saved.Id, draft with { SkillIds = [Guid.NewGuid()] }));
        Assert.Equal(draft.Members, Assert.Single(await nodes.GetGroupsAsync()).Members);
    }

    [Fact]
    public async Task Incomplete_drafts_cannot_replace_the_active_group_and_referenced_nodes_are_protected_until_release()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var executor = await harness.AddNodeAsync(NodeRole.Executor, "executor");
        var pipeline = await PipelineAsync(harness, executor.Id);
        var active = await nodes.CreateGroupAsync(pipeline);
        await nodes.SelectGroupAsync(active.Id);
        var incomplete = pipeline with { Name = "Draft", Members = pipeline.Members.Where(m => m.NodeId != executor.Id).ToArray() };
        var draft = await nodes.CreateGroupAsync(incomplete);
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.SelectGroupAsync(draft.Id));
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.UpdateGroupAsync(active.Id, incomplete with { Name = "Broken" }));
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.DeleteGroupAsync(active.Id));
        Assert.Equal(active.Id, Assert.Single(await nodes.GetGroupsAsync(), g => g.IsActive).Id);
        Assert.Equal(1, Assert.Single(await nodes.GetActiveAsync(NodeRole.Executor)).Priority);
        Assert.True((await nodes.GetPipelineStatusAsync()).IsReady);

        await nodes.SelectGroupAsync(null);
        Assert.True(await nodes.DeleteGroupAsync(active.Id));
        var remainingMember = incomplete.Members[0].NodeId;
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.DeleteAsync(remainingMember));
        Assert.True(await nodes.DeleteGroupAsync(draft.Id));
        Assert.True(await nodes.DeleteAsync(remainingMember));
    }

    [Fact]
    public async Task A_running_turn_keeps_its_reviewer_and_skills_when_a_new_group_takes_over()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var executor = await harness.AddNodeAsync(NodeRole.Executor, "executor");
        var reviewer = await harness.AddNodeAsync(NodeRole.Reviewer, "first-reviewer", isActive: false);
        var other = await harness.AddNodeAsync(NodeRole.Reviewer, "next-reviewer");
        var pipeline = await PipelineAsync(harness, executor.Id);
        var skills = await SkillsAsync(harness, "first", "next");
        var first = await nodes.CreateGroupAsync(pipeline with { Members = [.. pipeline.Members, new(reviewer.Id, 1)], SkillIds = [skills[0]] });
        var next = await nodes.CreateGroupAsync(pipeline with { Name = "Next", Members = [.. pipeline.Members, new(other.Id, 1)], SkillIds = [skills[1]] });
        await nodes.SelectGroupAsync(first.Id);
        using (nodes.BeginTurn())
        {
            var planner = Assert.Single(await nodes.GetActiveAsync(NodeRole.Planner));
            Assert.Equal(skills[0], Assert.Single(planner.Skills).SkillId);
            await nodes.SelectGroupAsync(next.Id);
            var during = Assert.Single(await nodes.GetActiveAsync(NodeRole.Reviewer));
            Assert.Equal(reviewer.Id, during.Id);
            Assert.Equal(skills[0], Assert.Single(during.Skills).SkillId);
        }
        var after = Assert.Single(await nodes.GetActiveAsync(NodeRole.Reviewer));
        Assert.Equal(other.Id, after.Id);
        Assert.Equal(skills[1], Assert.Single(after.Skills).SkillId);
    }

    [Fact]
    public async Task Active_group_keeps_its_only_executor_and_the_store_distinguishes_personal_and_group_skills()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var executor = await nodes.CreateAsync(Executor([]) with { IsActive = false });
        var pipeline = await PipelineAsync(harness, executor.Id);
        var group = await nodes.CreateGroupAsync(pipeline with { SkillIds = await SkillsAsync(harness, "shared") });
        await nodes.SelectGroupAsync(group.Id);
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.UpdateAsync(executor.Id, Executor([]) with { Role = NodeRole.Reviewer }));
        Assert.True((await nodes.GetPipelineStatusAsync()).IsReady);
        var store = harness.Service<ISkillService>();
        var skill = Assert.Single(await store.GetSkillsAsync("shared"));
        Assert.Equal(0, skill.NodeCount);
        Assert.Equal(1, skill.GroupCount);
        Assert.Equal(group.Name, Assert.Single((await store.GetSkillAsync(skill.Id))!.GroupNames));
    }

    private static async Task<SaveNodeGroupRequest> PipelineAsync(OrchestrationHarness harness, Guid? executorId = null)
    {
        var planner = await harness.AddNodeAsync(NodeRole.Planner, "planner");
        var wrapper = await harness.AddNodeAsync(NodeRole.Wrapper, "wrapper");
        List<NodeGroupMemberDto> members = [new(planner.Id, 1), new(wrapper.Id, 1)];
        if (executorId is { } id) members.Add(new(id, 1));
        return new("Team", null, members, []);
    }

    private static SaveNodeRequest Executor(Guid[] skills) => new("Executor", NodeRole.Executor, "executor", null, 4096, 2, 100, null, true, skills);

    private static async Task<Guid[]> SkillsAsync(OrchestrationHarness harness, params string[] names)
    {
        await using var db = await harness.CreateDbAsync();
        var source = new SkillSource
        {
            Name = names[0], Url = $"https://example.org/{names[0]}", Kind = SkillSourceKind.Git, Status = SkillSourceStatus.Ready,
            Skills = names.Select(name => new Skill { Name = name, RelativeDir = name, Content = $"Fixture rule: {name}" }).ToList()
        };
        db.SkillSources.Add(source);
        await db.SaveChangesAsync();
        return source.Skills.Select(s => s.Id).ToArray();
    }

    private static void AssertSkills(string prompt, params string[] names) =>
        Assert.Equal(names.Select(name => $"Fixture rule: {name}"), prompt.Split('\n').Where(line => line.StartsWith("Fixture rule: ", StringComparison.Ordinal)));
}
