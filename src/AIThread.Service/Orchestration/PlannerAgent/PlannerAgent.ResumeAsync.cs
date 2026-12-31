using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerAgent
{
    // Continues a conversation paused by ask_user: the developer's reply becomes the result of that tool call.
    public async Task<PlanningResult> ResumeAsync(
        PlannerInput input,
        PlannerConversation conversation,
        string toolResult,
        ThreadRecorder recorder,
        ClientProgress progress,
        CancellationToken cancellationToken)
    {
        if (input.Nodes.Count == 0) throw new OrchestrationException(Lang.T("Belum ada node Planner aktif. Tambahkan di menu Node.", "No active Planner node yet. Add one in the Node menu."));

        recorder.Workflow.Bind(input.Project, input.Scope, input.Request, secrets);
        await using var preparation = PlannerPreparation.Start(input, recorder.Workflow, secrets, structure, cancellationToken);
        input = await WithAccountsAsync(input, recorder, cancellationToken);
        // The planner that asked, when it is still active; otherwise the preferred one takes the conversation over.
        var node = input.Nodes.FirstOrDefault(n => n.Id == conversation.NodeId) ?? input.Nodes[0];
        IReadOnlyList<ToolsNodeGroup> groups = input.GitOnly is not null ? [] : await ToolsNodeGroupsAsync(node, conversation.CanBuild, conversation.CanGit,
            !input.AnswerOnly && input.Settings.CommandToolEnabled, !input.AnswerOnly && input.Settings.WebFetchEnabled, cancellationToken);
        var messages = conversation.Messages;
        var directRead = CanReadDirectly(node, groups);
        messages[0] = await SystemMessageAsync(node, groups, directRead, input.AutoTesting, input.UnitTests?.Settings.Authoring, input.Stream, cancellationToken);
        if (conversation.Technical is { } technical)
            TechnicalChoices.Remember(technical, input, recorder.Thread.Id, toolResult, secrets, cancellationToken);
        messages.Add(ChatMessages.Tool(conversation.AskCallId, toolResult));
        if (ThreadTestPolicy.Skip(input.Request.Prompt)) messages.Add(ChatMessages.User(ThreadTestPolicy.Skipped));

        var run = new PlannerRun
        {
            Messages = messages,
            DirectRead = directRead,
            DirectReadLimit = DirectReadLimit(node),
            DirectReadChars = conversation.DirectReadChars,
            Node = node,
            Step = conversation.Step,
            Tokens = conversation.Tokens,
            CachedTokens = conversation.CachedTokens,
            ToolsNodeTokens = conversation.ToolsNodeTokens,
            QuestionsAsked = conversation.QuestionsAsked,
            CanBuild = conversation.CanBuild,
            CanGit = conversation.CanGit,
            MaxSteps = input.Settings.PlannerMaxSteps == 0 ? 0
                : Math.Max(input.Settings.PlannerMaxSteps, conversation.Step + StepsAfterAnswer),
            Groups = groups
        };
        return await RunAsync(input, run, new WorkspaceTools(input.Scope, secrets), recorder, progress, cancellationToken);
    }
}
