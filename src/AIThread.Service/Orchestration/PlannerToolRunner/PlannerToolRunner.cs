using AIThread.Common.Options;
using AIThread.Service.Interfaces;
using AIThread.Service.Workspace;
using Microsoft.Extensions.Options;

namespace AIThread.Service.Orchestration;

// Runs the read-only investigation tools (git included), run_build, run_tests, run_command and the background
// processes (start_process, process_output, stop_process), for the planner and for the tools nodes it delegates tools to.
// prefix marks the progress lines of a tools node ("#1 › "); empty for the planner itself.
public sealed partial class PlannerToolRunner(
    IMemoryService memoryService,
    IGitEnvironmentTracker environments,
    IBusinessEnvService environmentWiki,
    IContextKeeper contextKeeper,
    IBuildRunner buildRunner,
    ICodeMapper codeMapper,
    IFunctionCallQueue functionCalls,
    ICodeSkeletonTools skeleton,
    IUnitTestStage unitTests,
    ISecretGuard secrets,
    ICommandRunner commandRunner,
    IApprovalService approvals,
    IBackgroundProcesses processes,
    IWebFetcher webFetcher,
    IDatabaseQueryService databases,
    IDatabaseBackupStore databaseBackups,
    IThreadArtifacts artifacts,
    IOptions<AIThreadOptions> options) : IPlannerToolRunner, IDisposable
{
    private readonly SemanticReferences _references = new();

    public void Dispose() => _references.Dispose();

    // Prod changes rehearsed in this process (thread + database + statement): the next card for the same change offers
    // no second rehearsal.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _rehearsed = new(StringComparer.Ordinal);

    // Tables a rehearsal copies at most: the changed one first, then the others the statement names.
    private const int MaxRehearsalTables = 5;

    private const int ProgressQueryChars = 60;

    // process_output returns this many last lines unless asked (at most MaxTailLines); stop_process StopTailLines.
    private const int DefaultTailLines = 100;
    private const int MaxTailLines = 500;
    private const int StopTailLines = 30;

    // The most of a web page (as text) one web_fetch hands the model; max_chars may ask for less.
    public const int MaxFetchChars = 24_000;

}
