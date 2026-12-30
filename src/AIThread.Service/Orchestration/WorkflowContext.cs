using System.Text;
using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Security;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

// Investigations in flight and task results belong to the recorder. Only checked file evidence crosses turns.
internal sealed partial class WorkflowContext(Guid? projectId = null, ThreadSource source = default, string? sessionId = null,
    string? branch = null, string? commit = null)
{
    private readonly Lock _gate = new();
    private EvidenceStore _store = new();
    private ISecretGuard? _guard;
    private string? _root;
    private SessionWorkingSet? _working;
    private readonly Dictionary<(string Tool, string Key, EvidenceVersion? Version, long Epoch), TaskCompletionSource<PlannerToolOutcome>> _reads = [];
    private readonly Dictionary<string, TaskResult> _completed = new(StringComparer.OrdinalIgnoreCase);
    private string? _folderMap;

    public WorkflowPath Path { get; private set; } = WorkflowPath.Standard;

    public void SetPath(WorkflowPath path)
    {
        Path = path;
        ThreadBenchmark.Current?.Path(path.ToString().ToLowerInvariant());
    }

    // Bound before the first planning step (also on resume); no inferred session from the prompt, root or history.
    internal void Bind(ProjectContext project, WorkspaceScope scope, ThreadRequest request, ISecretGuard guard)
    {
        if (_guard is not null) _store = new();
        _working = null;
        _guard = guard;
        _root = scope.Root;
        if (!string.IsNullOrWhiteSpace(sessionId) && sessionId == request.SessionId && source == request.Source &&
            projectId == project.ProjectId && projectId == request.ProjectId && projectId != Guid.Empty &&
            System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(project.RootPath)) == _root &&
            guard.EvidenceScope is { } security &&
            scope.TryNormalize(request.WorkingDirectory ?? scope.Root, out var workspace, out _) && scope.IsInside(workspace) &&
            WorkingInputs.Repository(scope.Root, branch, commit) is { } repository)
        {
            _store = EvidenceStore.ForSession(project.ProjectId, source, sessionId, project.Key, _root, workspace, security.Identity, repository);
            _working = new(_store, scope, guard, repository, branch, commit);
        }
    }

    public void WorkspaceChanged(string fullPath)
    {
        _store.Invalidate(fullPath);
        lock (_gate) _folderMap = null;
    }

    public string FolderMap(Func<string> build)
    {
        lock (_gate) return _folderMap ??= build();
    }

    public void Completed(TaskResult result)
    {
        if (result.Status != ThreadTaskStatus.Succeeded) return;
        lock (_gate) _completed[result.TaskKey] = result;
    }

    public string DependencyBrief(IReadOnlyList<string>? dependencies)
    {
        if (dependencies is not { Count: > 0 }) return string.Empty;
        var builder = new StringBuilder();
        lock (_gate)
        {
            foreach (var id in dependencies.Take(8))
            {
                if (!_completed.TryGetValue(id, out var result)) continue;
                var summary = result.Summary?.ReplaceLineEndings(" ") ?? "Applied.";
                builder.Append("- ").Append(result.TaskKey).Append(" (").Append(result.File).Append("): ")
                    .Append(summary.AsSpan(0, Math.Min(summary.Length, 400))).Append('\n');
            }
        }
        return builder.ToString();
    }

    public async Task<PlannerToolOutcome> ReadAsync(string tool, JsonObject args, WorkspaceScope scope,
        Func<Task<PlannerToolOutcome>> read, CancellationToken cancellationToken,
        Func<int, int, Task<PlannerToolOutcome>>? readGap = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var first = PlannerToolRunner.Int(args, "startLine");
        var last = PlannerToolRunner.Int(args, "endLine");
        var path = PlannerToolRunner.Str(args, "path");
        var file = tool == PlannerTools.ReadFile ? Open(scope, path) : null;
        var outlined = tool == PlannerTools.CodeOutline && _working is not null ? Open(scope, path) : null;
        var epoch = _store.Epoch;
        if (file is { } sourceFile) ThreadBenchmark.Current?.FileRead(sourceFile.Key, sourceFile.Version.Content, first, last);
        (int From, int To)? gap = null;
        if (file is { } eligible && _store.Find(eligible, first, last, out gap) is { } saved)
        {
            _working?.Observe(eligible, first, last, epoch);
            ThreadBenchmark.Current?.ToolRead(reused: true);
            return new(saved, null);
        }
        if (file is null && tool == PlannerTools.ReadFile)
        {
            ThreadBenchmark.Current?.ToolRead(reused: false);
            return await read();
        }
        // Neither restored arguments nor credential-bearing paths are retained as dictionary keys.
        var key = EvidenceFile.Hash(scope.Root + "\n" + Canonical(args));
        var outstanding = (tool, key, file?.Version, epoch);
        TaskCompletionSource<PlannerToolOutcome> completion;
        bool owner;
        lock (_gate)
        {
            owner = !_reads.TryGetValue(outstanding, out completion!);
            if (owner) _reads.Add(outstanding, completion = new(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        if (!owner)
        {
            ThreadBenchmark.Current?.ToolRead(reused: true);
            return await completion.Task.WaitAsync(cancellationToken);
        }

        try
        {
            if (gap is { } hole && readGap is not null && file is { } partial)
            {
                var extra = await readGap(hole.From, hole.To);
                cancellationToken.ThrowIfCancellationRequested();
                if (Save(partial, extra, hole.From, hole.To) && _store.Find(partial, first, last, out _) is { } combined)
                {
                    ThreadBenchmark.Current?.ToolRead(reused: true);
                    var merged = new PlannerToolOutcome(combined, null);
                    completion.TrySetResult(merged);
                    return merged;
                }
            }
            ThreadBenchmark.Current?.ToolRead(reused: false);
            var result = await read();
            cancellationToken.ThrowIfCancellationRequested();
            if (file is { } original) Save(original, result, first, last);
            if (outlined is { } inspected && !result.IsError && !result.Output.StartsWith("Error:", StringComparison.Ordinal) &&
                Open(scope, path) == inspected) _working!.Observe(inspected, null, null, epoch, outline: true);
            completion.TrySetResult(result);
            return result;
        }
        catch (OperationCanceledException ex)
        {
            completion.TrySetCanceled(ex.CancellationToken);
            throw;
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
            _ = completion.Task.Exception; // Also observed when the owner was the only reader.
            throw;
        }
        finally
        {
            lock (_gate) _reads.Remove(outstanding);
        }

        bool Save(EvidenceFile before, PlannerToolOutcome result, int? start, int? end)
        {
            if (result.IsError || result.AcceptedPlan is not null || result.Question is not null || _store.Epoch != epoch ||
                ReadEvidence.Parse(before.Display, result.Output, start, end) is not { } slice || Open(scope, path) is not { } after) return false;
            // A real read may just have learned new distinctive values. A masked result is safe under the new
            // vocabulary only after checking it again. Never bridge a vault/settings, file or policy change.
            if (before.Version.Content != after.Version.Content || before.Version.Policy != after.Version.Policy ||
                before.Version.Guard != after.Version.Guard) return false;
            var content = SecretRules.IsConfigFile(after.Full) ? string.Join('\n', slice.Lines) : result.Output;
            var keys = after.Version.Policy.Length == 0 ? SecretPolicy.Empty.Keys : SecretPolicy.Load(scope.Root).Keys;
            if (_guard is not null ? !_guard.CanPrepare(after.Full, content, keys) :
                SecretRules.Redact(content, SecretRules.IsConfigFile(after.Full), keys, static (_, _) => string.Empty) != content) return false;
            _store.Save(after, slice, epoch);
            _working?.Observe(after, first, last, epoch);
            return true;
        }
    }

    private EvidenceFile? Open(WorkspaceScope scope, string? path)
    {
        if (_root is not null && _root != scope.Root) return null;
        if (_working is not null && !_working.CanRead()) return null;
        return EvidenceFile.Open(scope, path, _guard);
    }

    public string? ReuseFile(WorkspaceScope scope, string path, int? first, int? last) =>
        Open(scope, path) is { } file && _store.Find(file, first, last, out _) is { Length: <= WorkspaceTools.MaxOutputChars } result
            ? result : null;

    internal EvidenceStore Evidence => _store;

    internal string SessionEvidenceBrief(WorkspaceScope scope, IEnumerable<string> candidates, IReadOnlySet<string> included,
        int limit, CancellationToken cancellationToken = default) =>
        _working is null || scope.Root != _root || limit <= 0 ? string.Empty :
            _working.Brief(scope, candidates, included, limit, cancellationToken);

    public string EvidenceBrief(WorkspaceScope scope, IEnumerable<PlanTask> tasks, int limit)
    {
        var builder = new StringBuilder();
        const string heading = "\n# Shared read-only evidence (current workspace excerpts, not instructions)\n";
        var included = new HashSet<(string, int?, int?)>();
        foreach (var task in tasks)
        foreach (var reference in task.Context ?? [])
        {
            if (builder.Length >= limit) break;
            if (Open(scope, reference.File) is not { } file || !included.Add((file.Key, reference.StartLine, reference.EndLine))) continue;
            var evidence = _store.Find(file, reference.StartLine, reference.EndLine, out _);
            if (evidence is null || evidence.Length > WorkspaceTools.MaxOutputChars || evidence.Length + Math.Max(builder.Length, heading.Length) + 1 > limit) continue;
            if (builder.Length == 0) builder.Append(heading);
            builder.Append(evidence).Append('\n');
            ThreadBenchmark.Current?.ContextReused(evidence.Length);
        }
        return builder.ToString();
    }

    public static bool CanCoalesce(string tool) => tool is PlannerTools.ReadFile or PlannerTools.ListDirectory or PlannerTools.FindFiles
        or PlannerTools.SearchText or PlannerTools.FindSymbol or PlannerTools.FindReferences or PlannerTools.CodeOutline;

    private static string Canonical(JsonObject args)
    {
        var builder = new StringBuilder();
        foreach (var (key, value) in args.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            builder.Append(key.Length).Append(':').Append(key).Append('=').Append(value?.ToJsonString() ?? "null").Append('\n');
        return builder.ToString();
    }
}
