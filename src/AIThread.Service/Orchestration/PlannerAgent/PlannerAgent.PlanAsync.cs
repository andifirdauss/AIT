using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Verification;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerAgent
{
    // Tujuan: menyusun dan menjalankan sesi perencanaan berdasarkan node, brief, tool, dan kemampuan project.
    // Proses: memvalidasi node Planner, membangun brief, menentukan akses langsung, lalu memulai PlannerRun.
    public async Task<PlanningResult> PlanAsync(PlannerInput input, ThreadRecorder recorder, ClientProgress progress, CancellationToken cancellationToken)
    {
        if (input.Nodes.Count == 0) throw new OrchestrationException(Lang.T("Belum ada node Planner aktif. Tambahkan di menu Node.", "No active Planner node yet. Add one in the Node menu."));

        recorder.Workflow.Bind(input.Project, input.Scope, input.Request, secrets);
        await using var preparation = PlannerPreparation.Start(input, recorder.Workflow, secrets, structure, cancellationToken);
        input = await WithAccountsAsync(input, recorder, cancellationToken);
        var tools = new WorkspaceTools(input.Scope, secrets);
        var build = input.Settings.BuildEnabled ? BuildCommandResolver.Resolve(input.Project.RootPath, input.Project.Modules, null, out _) : null;
        ThreadBenchmark.Current?.BeginBrief();
        var (brief, relevant) = await BuildBriefAsync(input, tools, build, recorder, cancellationToken);
        if (recorder.Lessons.Count > 0)
            recorder.Log(AIThread.Common.Enums.ActivityLevel.Info, Lang.T($"Planner menerima {recorder.Lessons.Count} pelajaran regresi terkait.",
                $"Planner received {recorder.Lessons.Count} relevant regression lesson(s)."));
        ThreadBenchmark.Current?.EndBrief(input, brief, recorder.Thread.GitBaseCommit);
        if (!progress.Compact) await progress.StepAsync(LabelLine(input.CodeMap, relevant, input.LabelsFromSession), cancellationToken, hang: 3);
        var canGit = GitTools.IsRepository(input.Scope.Root);
        var groups = await ToolsNodeGroupsAsync(input.Nodes[0], build is not null, canGit, input.Settings.CommandToolEnabled, input.Settings.WebFetchEnabled, cancellationToken);

        var directRead = CanReadDirectly(input.Nodes[0], groups);
        var run = new PlannerRun
        {
            Messages = [await SystemMessageAsync(input.Nodes[0], groups, directRead, input.AutoTesting, input.UnitTests?.Settings.Authoring, input.Stream, cancellationToken), ChatMessages.User(brief, input.Request.Images)],
            DirectRead = directRead,
            DirectReadLimit = DirectReadLimit(input.Nodes[0]),
            Node = input.Nodes[0],
            CanBuild = build is not null,
            CanGit = canGit,
            MaxSteps = input.Settings.PlannerMaxSteps,
            Groups = groups
        };
        return await RunAsync(input, run, tools, recorder, progress, cancellationToken);
    }
}
