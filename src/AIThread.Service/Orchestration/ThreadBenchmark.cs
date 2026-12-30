using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Memory;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

// One scope per initial orchestration, flowing to parallel tools and early batches. Save only on a pause or at
// the answer, before extraction/context keeping; a manual retry must not rewrite the first attempt's sample.
internal sealed class ThreadBenchmark : IDisposable
{
    private static readonly AsyncLocal<ThreadBenchmark?> Active = new();
    public static ThreadBenchmark? Current => Active.Value;
    private readonly ThreadBenchmark? _previous = Current;
    private readonly Lock _gate = new();
    private readonly Dictionary<(NodeRole, string), ModelUsageDto> _usage = [];
    private readonly AsyncLocal<(string? Key, string? Kind)> _executing = new();
    private readonly Dictionary<string, ExecutorTaskSampleDto> _answers = new(StringComparer.OrdinalIgnoreCase);
    private string? _scope;
    private bool _fileOperations;
    private bool _expectsTesting;
    private string? _firstReviewer;
    private readonly Stopwatch _clock;
    private ThreadBenchmarkDto _sample;
    private ThreadTokenUsage _tokens;
    private readonly bool _hasFullUsage;

    private long? _briefStart;
    private int _longReads, _businessReads;
    private readonly long _priorActiveMs;
    private readonly bool _firstExecutionClockKnown;
    private string? _path;
    private long _toolReads, _reusedToolReads, _reusedContextChars;
    private long? _firstExecutionMs, _criticalPathMs, _idleSlotMs;
    private readonly List<WorkflowStepDto> _steps = [];
    private int? _slots;
    private long? _verificationMs;
    private HashSet<(string PathKey, string Content, int? First, int? Last)>? _readRanges;
    private int _fileReads, _repeatedFileReads;
    private Dictionary<Guid, string?>? _written;
    private int _revision, _builds, _repeatedBuilds;
    private int? _lastBuildRevision;
    private long? _reviewWaitMs, _fixMs;
    public long Now => ActiveMs;

    private ThreadTokenUsage? MeasuredUsage => _hasFullUsage && (_tokens.Input > 0 || _tokens.Output > 0) ? _tokens : null;

    public ThreadTokenUsage? TokenUsage()
    {
        lock (_gate) return MeasuredUsage;
    }

    public void ScheduleLimit(int slots) => _slots = slots;
    public void VerificationTime(long? elapsed) => _verificationMs = elapsed;
    public void RecordStep(WorkflowStepDto step) { lock (_gate) if (!_closed) _steps.Add(step); }
    private bool _closed;

    public ThreadBenchmark(Stopwatch clock, string? paused)
    {
        _clock = clock;
        var savedSample = Read(paused);
        _tokens = savedSample?.TokenUsage ?? default;
        _hasFullUsage = savedSample?.TokenUsage is not null || savedSample?.Usage.Any(u => u.Tokens > 0) != true;
        _sample = savedSample ?? new ThreadBenchmarkDto("unknown", "", null, null, 0, 0, 0, null, null, null, 0, 0, []);
        // A legacy pause has no active-time checkpoint; the current segment alone would understate the latency.
        _firstExecutionClockKnown = savedSample is null || savedSample.Workflow?.PausedActiveMs is >= 0;
        if (_sample.Workflow is { } workflow)
        {
            _priorActiveMs = Math.Max(0, workflow.PausedActiveMs.GetValueOrDefault());
            if (workflow.Steps is not null) _steps.AddRange(workflow.Steps);
            _slots = workflow.SlotLimit;
            _path = KnownPath(workflow.Path);
            _toolReads = Math.Max(0, workflow.ToolReads);
            _reusedToolReads = Math.Clamp(workflow.ReusedToolReads, 0, _toolReads);
            _reusedContextChars = Math.Max(0, workflow.ReusedContextChars);
            _firstExecutionMs = Nonnegative(workflow.FirstExecutionMs);
            _criticalPathMs = Nonnegative(workflow.CriticalPathMs);
            _idleSlotMs = Nonnegative(workflow.IdleSlotMs);
            // No file identity crosses a pause. Continue counting, but never infer a match across segments.
            if (workflow.Performance is { } performance)
            {
                _fileReads = performance.FileReads;
                _repeatedFileReads = performance.RepeatedFileReads;
            }
        }
        foreach (var row in _sample.Usage) _usage[(row.Role, row.Model)] = row;
        if (_sample.ExecutorEvidence is { Tasks: not null } saved)
        {
            _scope = saved.Scope;
            foreach (var task in saved.Tasks)
                if (task is { TaskKey.Length: > 0 }) _answers[task.TaskKey] = task;
        }
        Active.Value = this;
    }

    public void Dispose() => Active.Value = _previous;

    // Called inside the catalog's async method: the caller's ExecutionContext retains its own scope.
    public static void LeaveForCatalog() => Active.Value = null;

    public static ThreadBenchmarkDto? Read(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<ThreadBenchmarkDto>(json) is { Usage: not null } sample ? sample : null; }
        catch (JsonException) { return null; }
    }

    public void Configure(AiNode planner, IReadOnlyList<AiNode> executors, AiNode? wrapper, AiNode? tester, RuntimeSettings settings)
    {
        // Never serialize RuntimeSettings (it contains credentials) or expose prompts to the history endpoint.
        var configuration = Fingerprint(new
        {
            planner = Node(planner), executors = executors.Select(Node), wrapper = wrapper is null ? null : Node(wrapper),
            tester = tester is null ? null : Node(tester), settings.MaxParallelTasks, settings.ExecutorMaxRetries,
            settings.PlannerMaxSteps, settings.MaxFixRounds, settings.BuildEnabled, settings.EarlyExecution
        });
        _sample = _sample with { Configuration = configuration };

        static object Node(AiNode n) => new
        {
            n.Id, n.Model, n.Temperature, n.MaxConcurrency, n.MaxTokens, n.Priority, n.FallbackNodeId, n.AutoTesting,
            n.DirectRead, n.DirectReadPercent, n.SystemPrompt,
            skills = n.Skills.Select(s => new { s.SkillId, hash = s.Skill?.ContentHash }),
            delegation = n.ToolDelegations.OrderBy(d => d.Tool, StringComparer.Ordinal).Select(d => new { d.Tool, d.ToolsNodeId, model = d.ToolsNode?.Model })
        };
    }

    // A planner can pause after early batches. Do not combine answers from two different pools on resume.
    public void StartExecutors(string scope)
    {
        if (_scope != scope) _answers.Clear();
        _scope = scope;
    }

    // Called inside RunTaskAsync. Its execution context, unlike the shared benchmark, belongs to just this task.
    public void Executing(string key, string kind) => _executing.Value = (key, kind);

    public void ExecutionStarted()
    {
        lock (_gate)
            if (!_closed && _firstExecutionClockKnown) _firstExecutionMs ??= ActiveMs;
    }

    public void ExecutionSchedule(long criticalPathMs, long idleSlotMs)
    {
        lock (_gate)
        {
            if (_closed) return;
            _criticalPathMs ??= criticalPathMs;
            _idleSlotMs ??= idleSlotMs;
        }
    }

    public void ToolRead(bool reused)
    {
        lock (_gate)
        {
            if (_closed) return;
            _toolReads++;
            if (reused) _reusedToolReads++;
        }
    }

    // A request, not a disk read: a cache hit can be a different range or originate in another thread.
    internal void FileRead(string pathKey, string content, int? first, int? last)
    {
        lock (_gate)
        {
            if (_closed) return;
            _fileReads++;
            if (!(_readRanges ??= []).Add((pathKey, content, first, last))) _repeatedFileReads++;
        }
    }

    internal void Written(Guid snapshotId, string? hash)
    {
        lock (_gate)
        {
            if (_closed) return;
            _written ??= [];
            if (_written.TryGetValue(snapshotId, out var prior) && prior == hash) return;
            _written[snapshotId] = hash;
            _revision++;
        }
    }

    // Verification uses one fixed build command across rounds. This cannot observe external writes.
    internal void Built()
    {
        lock (_gate)
        {
            if (_closed) return;
            _builds++;
            if (_lastBuildRevision == _revision) _repeatedBuilds++;
            _lastBuildRevision = _revision;
        }
    }

    internal void ReviewWait(long ms) => _reviewWaitMs = (_reviewWaitMs ?? 0) + ms;
    internal void FixTime(long ms) => _fixMs = (_fixMs ?? 0) + ms;

    public void ContextReused(int characters)
    {
        if (characters <= 0) return;
        lock (_gate)
            if (!_closed) _reusedContextChars += characters;
    }

    public void Path(string key)
    {
        if (KnownPath(key) is not { } path) return;
        lock (_gate)
            if (!_closed) _path = path;
    }

    private long ActiveMs => _priorActiveMs + _clock.ElapsedMilliseconds;

    private static string? KnownPath(string? key) => key is "direct" or "fast" or "standard" or "deep" ? key : null;
    private static long? Nonnegative(long? value) => value is >= 0 ? value : null;

    public void BeginBrief() => _briefStart = Stopwatch.GetTimestamp();

    public void IndexRead(bool business)
    {
        if (_briefStart is null) return;
        if (business) Interlocked.Increment(ref _businessReads);
        else Interlocked.Increment(ref _longReads);
    }

    public void EndBrief(PlannerInput input, string brief, string? commit)
    {
        var duration = _briefStart is { } start ? (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds : 0;
        _briefStart = null;
        // Same commit alone is insufficient: a dirty checkout, different conversation, images or memory can change the answer.
        string? key = null;
        if (input.OutsideChanges is { Clean: true } && !string.IsNullOrEmpty(commit) && input.UnitTests?.Report.Restored.Count is not > 0)
            key = Fingerprint(new
            {
                input.Project.ProjectId, commit, prompt = Hash(input.Request.Prompt), brief = Hash(brief),
                images = input.Request.Images?.Select(i => new { i.MediaType, data = Hash(i.Data) })
            });
        _sample = _sample with { BriefMs = duration, LongReads = _longReads, BusinessReads = _businessReads, CaseKey = key };
    }

    public void BeforePlanner() => _sample = _sample with { BeforePlannerMs = _clock.ElapsedMilliseconds };

    public void Plan(ThreadPlan plan)
    {
        var tasks = plan.Tasks;
        _fileOperations = tasks.Any(t => t.IsFileOperation);
        _expectsTesting = plan.Test is { IsRunnable: true };
        var kind = tasks.Count switch
        {
            0 => "answer",
            1 when tasks[0].Action == PlanTask.Edit => "singleEdit",
            _ => "other"
        };
        if (tasks.Count > 1)
        {
            var layers = tasks.Select(t => CodeMapHeuristics.Layer(t.File)).ToHashSet();
            if (layers.Contains(MemoryLayer.Entry) && layers.Contains(MemoryLayer.UI)) kind = "apiUi";
        }
        var key = _sample.CaseKey;
        if (key is not null && plan.Test is { IsRunnable: true } test)
            key = Fingerprint(new { key, test.Level, test.BaseUrl, test.Scenarios });
        _sample = _sample with { Kind = kind, Tasks = tasks.Count, CaseKey = key };
    }

    public void Verified(ExecutionSummary original, VerificationReport? report, UnitTestReport? unit, TestingReport? testing, UnitTestSession? session)
    {
        var succeeded = original.Results.Count(r => r.Status == ThreadTaskStatus.Succeeded);
        var first = report?.Rounds.FirstOrDefault();
        var fixes = report?.Rounds.Count(r => r.FixTasks.Count > 0) ?? 0;
        // Only inspected changes enter the denominator. A timeout, locked build or missing reviewer verdict
        // alone is not a failed inspection. A later green round cannot turn the first one green.
        var failed = first?.Build?.Status == "failed" || first?.Review is { Approved: false, Error: null } || fixes > 0 ||
            first?.UnitTests is { Regressions.Count: > 0 } || first?.UnitTests is { Failed: > 0 } && report?.Outcome == VerificationReport.Failed ||
            unit?.Outcome == UnitTestReport.Failed || testing?.Outcome == TestingReport.Failed;
        var passed = ChangeEvidence.HasPassingCheck(report) || unit?.Outcome == UnitTestReport.Passed || testing?.Outcome == TestingReport.Passed;
        var inconclusive = report?.Outcome == VerificationReport.Unverified || testing?.Outcome == TestingReport.Blocked;
        bool? firstPass = failed ? false : !passed || inconclusive ? null : succeeded == _sample.Tasks;
        _sample = _sample with { Succeeded = succeeded, FirstPass = firstPass, FixRounds = fixes };
        if (_answers.Count > 0 && !_fileOperations && original.Results.Count == _sample.Tasks && unit?.Restored.Count is not > 0
            && (!_expectsTesting || testing is not null))
            ExecutorEvidence.Qualify(_answers, original.Results, report, unit, testing, session, _firstReviewer);
        if (_sample.CaseKey is not null)
        {
            // Compare like checks, not an approved review against a build or different unit test suites.
            var key = Fingerprint(new { _sample.CaseKey, command = report?.Command, review = first?.Review is not null,
                suites = unit?.Suites, tests = unit?.Tests.Select(t => t.Number).Order(StringComparer.Ordinal), level = testing?.Level });
            _sample = _sample with { CaseKey = key, Configuration = Fingerprint(new { _sample.Configuration, reviewer = report?.ReviewerModel }) };
        }
    }

    public void Reply(AiNode node, ChatCompletionResult result, TimeSpan elapsed)
    {
        lock (_gate)
        {
            if (_closed) return;
            _tokens = new(_tokens.Input + result.PromptTokens, _tokens.Output + result.CompletionTokens, _tokens.Cached + result.CachedTokens);
            var row = Row(node);
            _usage[(node.Role, node.Model)] = row with { Replies = row.Replies + 1, Tokens = row.Tokens + result.TotalTokens,
                CachedTokens = row.CachedTokens + result.CachedTokens, AnswerMs = row.AnswerMs + (long)elapsed.TotalMilliseconds };
            if (node.Role == NodeRole.Reviewer) _firstReviewer ??= node.Model;
            if (node.Role == NodeRole.Executor && _executing.Value is (string key, string kind))
            {
                // No answer before a fallback: the backup owns the sample. A correction, even by another
                // node, never creates a second first attempt or a fresh win.
                if (_answers.TryGetValue(key, out var previous))
                    _answers[key] = previous with { Corrected = true };
                else
                    _answers.Add(key, new ExecutorTaskSampleDto(key, node.Id, node.Model, kind, false));
            }
        }
    }

    public void ExecutorFinished(string taskKey, Guid initialNodeId, string action, long durationMs)
    {
        lock (_gate)
        {
            if (!_closed && _answers.TryGetValue(taskKey, out var sample) && sample.NodeId == initialNodeId)
                _answers[taskKey] = sample with { Action = action, DurationMs = durationMs };
        }
    }

    public void Queue(AiNode node, TimeSpan wait)
    {
        lock (_gate)
        {
            if (_closed) return;
            var row = Row(node);
            _usage[(node.Role, node.Model)] = row with { QueueMs = row.QueueMs + (long)wait.TotalMilliseconds };
        }
    }

    public void Fallback(AiNode from, AiNode to)
    {
        lock (_gate)
        {
            if (_closed) return;
            var row = Row(from);
            _usage[(from.Role, from.Model)] = row with { Fallbacks = row.Fallbacks + 1 };
            _usage.TryAdd((to.Role, to.Model), Row(to));
        }
    }

    public void Correction(AiNode node)
    {
        lock (_gate)
        {
            if (_closed) return;
            var row = Row(node);
            _usage[(node.Role, node.Model)] = row with { Corrections = row.Corrections + 1 };
        }
    }

    private ModelUsageDto Row(AiNode node) => _usage.TryGetValue((node.Role, node.Model), out var row)
        ? row : new ModelUsageDto(node.Role, node.Model, 0, 0, 0, 0, 0, 0, 0);

    public string Save(long? answerMs, long? testingMs = null)
    {
        lock (_gate)
        {
            _closed = true;
            _readRanges = null;
            _written = null;
            // A clarified request has further input beyond its first brief. Never pair it with an uninterrupted run.
            return JsonSerializer.Serialize(_sample with { AnswerMs = answerMs, CaseKey = answerMs is null ? null : _sample.CaseKey,
                Usage = _usage.Values.OrderBy(r => r.Role).ThenBy(r => r.Model, StringComparer.Ordinal).ToList(),
                TokenUsage = MeasuredUsage,
                Workflow = new WorkflowMetricsDto(_path, _toolReads, _reusedToolReads, _reusedContextChars,
                    _firstExecutionMs, _criticalPathMs, _idleSlotMs, answerMs is null && _firstExecutionClockKnown ? ActiveMs : null,
                    _slots, _steps.Count == 0 ? null : _steps.OrderBy(s => s.StartMs).ToArray(), _verificationMs)
                {
                    Performance = new(_fileReads, _repeatedFileReads, _builds, _repeatedBuilds, _reviewWaitMs, _fixMs, testingMs)
                },
                ExecutorEvidence = _scope is not null && _answers.Count > 0
                    ? new ExecutorEvidenceDto(_scope, _answers.Values.OrderBy(t => t.TaskKey, StringComparer.Ordinal).ToList()) : null });
        }
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));
    internal static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
