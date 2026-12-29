using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/nodes")]
public class NodesController(INodeService nodeService, INodeBenchmarkService benchmark, IWorkflowOptimizer optimizer,
    ISettingService settings) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<NodeDto>>>> GetAll(CancellationToken cancellationToken) =>
        ApiResponse<IReadOnlyList<NodeDto>>.Ok(await nodeService.GetAllAsync(cancellationToken));

    [HttpGet("health")]
    public ApiResponse<IReadOnlyDictionary<string, ModelHealthDto>> Health([FromServices] IModelHealth health) =>
        ApiResponse<IReadOnlyDictionary<string, ModelHealthDto>>.Ok(health.Snapshot());

    [HttpPost("background/{task}/test")]
    public async Task<ActionResult<ApiResponse<NodeTestResultDto>>> TestBackground(string task, CancellationToken cancellationToken) =>
        ApiResponse<NodeTestResultDto>.Ok(await nodeService.TestBackgroundAsync(task, cancellationToken));

    [HttpGet("pipeline")]
    public async Task<ActionResult<ApiResponse<PipelineStatusDto>>> Pipeline(CancellationToken cancellationToken) =>
        ApiResponse<PipelineStatusDto>.Ok(await nodeService.GetPipelineStatusAsync(cancellationToken));

    // Measures the models of the active nodes and estimates one small change; no thread, no file change, no memory.
    [HttpPost("benchmark")]
    public async Task<ActionResult<ApiResponse<NodeBenchmarkDto>>> Benchmark(CancellationToken cancellationToken) =>
        ApiResponse<NodeBenchmarkDto>.Ok(await benchmark.RunAsync(cancellationToken));

    [HttpGet("benchmark/planner-threads")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PlannerBenchmarkThreadDto>>>> PlannerThreads(CancellationToken cancellationToken) =>
        ApiResponse<IReadOnlyList<PlannerBenchmarkThreadDto>>.Ok(await benchmark.GetPlannerThreadsAsync(cancellationToken));

    [HttpGet("benchmark/changes")]
    public async Task<ActionResult<ApiResponse<ChangeBenchmarkDto>>> Changes(CancellationToken cancellationToken) =>
        ApiResponse<ChangeBenchmarkDto>.Ok(await benchmark.GetChangesAsync(cancellationToken));

    [HttpGet("benchmark/replay/{threadId:guid}")]
    public async Task<ApiResponse<WorkflowReplayDto>> Replay(Guid threadId, [FromQuery] int slots, CancellationToken cancellationToken) =>
        ApiResponse<WorkflowReplayDto>.Ok(await benchmark.ReplayAsync(threadId, slots, cancellationToken));

    [HttpPost("benchmark/compare-live")]
    public async Task<ApiResponse<WorkflowLiveDto>> CompareLive(WorkflowLiveRequest request, CancellationToken cancellationToken) =>
        ApiResponse<WorkflowLiveDto>.Ok(await benchmark.CompareLiveAsync(request, cancellationToken));

    [HttpGet("benchmark/optimizer")]
    public async Task<ApiResponse<WorkflowOptimizerDto>> Optimizer(CancellationToken cancellationToken) =>
        ApiResponse<WorkflowOptimizerDto>.Ok(optimizer.Report((await settings.GetRuntimeAsync(cancellationToken)).MaxParallelTasks));

    [HttpPut("benchmark/optimizer")]
    public async Task<ApiResponse<WorkflowOptimizerDto>> Optimize(WorkflowPolicyRequest request, CancellationToken cancellationToken) =>
        ApiResponse<WorkflowOptimizerDto>.Ok(optimizer.Configure(request, (await settings.GetRuntimeAsync(cancellationToken)).MaxParallelTasks));

    [HttpPost("benchmark/optimizer/undo")]
    public async Task<ApiResponse<WorkflowOptimizerDto>> UndoOptimization(CancellationToken cancellationToken) =>
        ApiResponse<WorkflowOptimizerDto>.Ok(optimizer.Undo((await settings.GetRuntimeAsync(cancellationToken)).MaxParallelTasks));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<NodeDto>>> Get(Guid id, CancellationToken cancellationToken) =>
        await nodeService.GetAsync(id, cancellationToken) is { } node
            ? ApiResponse<NodeDto>.Ok(node)
            : NotFound(ApiResponse<NodeDto>.Fail(Lang.T("Node tidak ditemukan.", "Node not found.")));

    [HttpPost]
    public async Task<ActionResult<ApiResponse<NodeDto>>> Create(SaveNodeRequest request, CancellationToken cancellationToken) =>
        ApiResponse<NodeDto>.Ok(await nodeService.CreateAsync(request, cancellationToken), Lang.T("Node ditambahkan.", "Node added."));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ApiResponse<NodeDto>>> Update(Guid id, SaveNodeRequest request, CancellationToken cancellationToken) =>
        await nodeService.UpdateAsync(id, request, cancellationToken) is { } node
            ? ApiResponse<NodeDto>.Ok(node, Lang.T("Node diperbarui.", "Node updated."))
            : NotFound(ApiResponse<NodeDto>.Fail(Lang.T("Node tidak ditemukan.", "Node not found.")));

    [HttpDelete("{id:guid}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid id, CancellationToken cancellationToken) =>
        await nodeService.DeleteAsync(id, cancellationToken)
            ? ApiResponse<bool>.Ok(true, Lang.T("Node dihapus.", "Node deleted."))
            : NotFound(ApiResponse<bool>.Fail(Lang.T("Node tidak ditemukan.", "Node not found.")));

    [HttpPost("{id:guid}/test")]
    public async Task<ActionResult<ApiResponse<NodeTestResultDto>>> Test(Guid id, CancellationToken cancellationToken) =>
        ApiResponse<NodeTestResultDto>.Ok(await nodeService.TestAsync(id, cancellationToken));

    // Every node with the role of this node falls back to FallbackNodeId (null clears them); the node itself keeps its own.
    [HttpPut("{id:guid}/fallback")]
    public async Task<ActionResult<ApiResponse<int>>> SetFallbackForRole(Guid id, FallbackAllRequest request, CancellationToken cancellationToken) =>
        await nodeService.SetFallbackForRoleAsync(id, request.FallbackNodeId, cancellationToken) is { } changed
            ? ApiResponse<int>.Ok(changed, Lang.T($"{changed} node diperbarui.", $"{changed} nodes updated."))
            : NotFound(ApiResponse<int>.Fail(Lang.T("Node tidak ditemukan.", "Node not found.")));
}
