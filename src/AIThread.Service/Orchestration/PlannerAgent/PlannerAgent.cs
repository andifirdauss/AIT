using System.Text.Json.Nodes;
using AIThread.Common.Entities;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Testing;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

// Nodes are the active planners in priority order; the first one plans, and its fallback chain (AiNode.FallbackNodeId)
// takes over when it is rate limited or down. CanAsk offers ask_user: the developer can answer (setting on, and a session the answer can come back through).
// CodeMap: module and layer of the files the request names, as far as known before planning (the first search layer).
// LabelsFromSession: set when the request names no file and CodeMap comes from the session instead (a follow-up).
// Files: the project files behind CodeMap, also those whose module is not known yet; the brief outlines them.
// AutoTesting: the planner node has Auto Testing on and a Tester node is active, so the plan must say how to test it.
// PreviousTurn: identity of the last investigated thread. Only unchanged evidence may be reused as current.
// UnitTests: the project's unit test catalog for this thread: the brief lists the related tests, and run_tests and the
// tests section of submit_plan are offered.
// SessionChanges: what the earlier threads of this chat changed, per module — what "this change" can refer to.
// OutsideChanges: the uncommitted files of the working tree changed without AIT (by hand, another CLI); null or empty: none.
// TestAccounts: the project's test accounts, with Auto Testing: listed in the brief, and the actors a scenario may name.
// CanApprove: the developer can be asked for permission (run_command, files outside the root): a session to answer in,
// or the thread page of a dashboard thread.
// Databases: the project databases (Project > Detail → Database) the database tools may reach; null or empty: none offered.
// Stream: where commit_tasks batches go (PlanStream); null: the planner submits the whole plan at once, as for a retry.
public sealed record PlannerInput(
    ThreadRequest Request,
    ProjectContext Project,
    IReadOnlyList<AiNode> Nodes,
    WorkspaceScope Scope,
    RuntimeSettings Settings,
    bool CanAsk = false,
    IReadOnlyList<Memory.CodeMapHit>? CodeMap = null,
    SessionLabelSource? LabelsFromSession = null,
    IReadOnlyList<string>? Files = null,
    bool AutoTesting = false,
    PreviousTurn? PreviousTurn = null,
    UnitTestSession? UnitTests = null,
    IReadOnlyList<SessionModuleChange>? SessionChanges = null,
    TestAccountSet? TestAccounts = null,
    bool CanApprove = false,
    IReadOnlyList<Databases.DatabaseTarget>? Databases = null,
    Git.OutsideChangeSet? OutsideChanges = null,
    PlanStream? Stream = null)
{
    internal bool AnswerOnly { get; init; }
    internal GitOperation? GitOnly { get; init; }
    internal bool NoEdits => AnswerOnly || GitOnly is not null;
    internal string? FocusedMember { get; init; }
    internal string? Impact { get; init; }
    internal IReadOnlyList<UnitTestCase>? ImpactTests { get; init; }
}

// Where the labels of a follow-up came from: the session's last thread (its prompt joins the keyword search), or —
// ThreadId null — the recent conversation or the session summary.
public sealed record SessionLabelSource(Guid? ThreadId, string? Prompt);

public sealed record PreviousTurn(Guid ThreadId);

// Node is the planner that finished (a fallback when the preferred one failed). Plan is null when the planner paused
// on a question instead (Pause). Steps and tokens are totals for the thread, including the run before a pause.
// MemoriesUsed counts the memories (and wiki pages) the planner read in this run.
// ToolsNodeTokens: spent by the tools nodes the planner delegated tools to (not part of Tokens).
// ModelTime: the planner model answering; ToolTime: its tool calls (investigate included); QueueTime: the wait for a planner slot.
public sealed record PlanningResult(ThreadPlan? Plan, int Steps, int Tokens, int CachedTokens, AiNode Node, PlannerPause? Pause = null, int MemoriesUsed = 0, int ToolsNodeTokens = 0,
    TimeSpan ModelTime = default, TimeSpan ToolTime = default, TimeSpan QueueTime = default);

public sealed record PlannerPause(PlannerQuestion Question, PlannerConversation Conversation);

public sealed record PlannerToolOutcome(string Output, ThreadPlan? AcceptedPlan, bool IsError = false, PlannerQuestion? Question = null);

// The expensive model explores the repository (read-only) and ends by calling submit_plan, through a 9router
// tool-calling loop. The planner's fallback node continues the same conversation when it is rate limited or down.
// Tools the planner node delegated (AiNode.ToolDelegations) are run by tools nodes behind investigate instead.
public sealed partial class PlannerAgent(
    INodeCaller caller,
    IMemoryService memoryService,
    INodeService nodeService,
    IPlannerToolRunner runner,
    IToolsNodeAgent toolsNodeAgent,
    INodePromptBuilder prompts,
    ICodeSkeletonTools skeleton,
    ICodeStructureService structure,
    IBusinessRuleService rules,
    ITeamActivityService team,
    IDeploymentService deployments,
    ISecretGuard secrets,
    ITestAccountStore accountStore,
    IApprovalService approvals, IRepositoryDiscovery? discovery = null, ILearningPolicyStore? learning = null) : IPlannerAgent
{
    private const int MaxRequestChars = 40_000;
    private const int MaxAttachedContextChars = 30_000;
    private const int MaxTextNudges = 2;
    private const int MaxQuestions = 2;

    // A resumed run always gets a few steps to act on the answer, even when the question came late.
    private const int StepsAfterAnswer = 3;


    // Part of the session's last prompt added to a follow-up's keyword search.
    private const int MaxSessionPromptChars = 2_000;

    // Outlines of the files the request names, put in the brief so the planner reads only the lines it needs.
    private const int MaxOutlinedFiles = 6;
    private const int MaxOutlineChars = 12_000;

    // The files the request names that are small enough to go in the brief whole.
    private const int MaxInlinedFiles = 3;
    private const int MaxInlinedFileLines = 200;
    private const int MaxInlinedChars = 16_000;

    // The module memory written out in the brief: the change log of at most this many modules (summary + newest entries).
    private const int MaxMemoryModules = 3;

    // Read after the memory index when a memory's change is elsewhere (GitChangeTracker.PresenceAsync).
    private const string NotInThisBranch =
        "Memory marked \"not in this branch\" describes a change that is not in the branch checked out here (committed on another branch, "
        + "or not committed yet by its author): its code may be missing or different here. Check the files before relying on it.\n";
    private const int MemoryChangesPerModule = 3;
    private const int MaxModuleMemoryChars = 14_000;

    // What AiNode.DirectReadPercent is a percentage of: the characters of tool output the planner reads itself, about
    // 50 000 tokens.
    private const long DirectReadBudgetChars = 200_000;

    // A planner turn still waiting on its model after this long gets an activity line, and another one each time this
    // much more passes: one turn of a large plan can take minutes, and the thread must not look stuck meanwhile.
    private static readonly TimeSpan SlowStepNotice = TimeSpan.FromMinutes(2);

    // Step is the last step taken; MaxSteps is when the planner is told to submit (one forced step may follow).
    // Investigations, ToolsNodeTokens and DirectReadChars are fields: parallel tool calls update them with Interlocked.
    // DirectRead: the planner runs its delegated tools itself; DirectReadLimit: the characters it may read that way (null = no limit).
    private sealed class PlannerRun
    {
        public int Investigations;
        public int ToolsNodeTokens;
        public long DirectReadChars;
        public int LocalLookups;

        public bool DirectRead { get; init; }
        public long? DirectReadLimit { get; init; }

        public required JsonArray Messages { get; init; }
        public required AiNode Node { get; set; }
        public int Step { get; set; }
        public int Tokens { get; set; }
        public int CachedTokens { get; set; }
        public int QuestionsAsked { get; set; }
        public TimeSpan ModelTime { get; set; }
        public TimeSpan ToolTime { get; set; }
        public TimeSpan QueueTime { get; set; }
        public bool CanBuild { get; init; }
        public bool CanGit { get; init; }
        public required int MaxSteps { get; init; }
        public bool Unlimited => MaxSteps == 0;
        public IReadOnlyList<ToolsNodeGroup> Groups { get; init; } = [];
        public HashSet<Guid> MemoriesRead { get; } = [];
    }
}
