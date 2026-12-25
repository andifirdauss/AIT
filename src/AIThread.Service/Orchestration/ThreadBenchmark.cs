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
    private readonly Stopwatch _clock;
    private ThreadBenchmarkDto _sample;
    private long? _briefStart;
    private int _longReads, _businessReads;
    private bool _closed;

    public ThreadBenchmark(Stopwatch clock, string? paused)
    {
        _clock = clock;
        _sample = Read(paused) ?? new ThreadBenchmarkDto("unknown", "", null, null, 0, 0, 0, null, null, null, 0, 0, []);
        foreach (var row in _sample.Usage) _usage[(row.Role, row.Model)] = row;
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

    public void Verified(ExecutionSummary original, VerificationReport? report, UnitTestReport? unit, TestingReport? testing)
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
        if (_sample.CaseKey is not null)
        {
            // Compare like checks, not an approved review against a build or different unit test suites.
            var key = Fingerprint(new { _sample.CaseKey, command = report?.Command, review = first?.Review is not null,
                suites = unit?.Suites, tests = unit?.Tests.Select(t => t.Number).Order(StringComparer.Ordinal), level = testing?.Level });
            _sample = _sample with { CaseKey = key, Configuration = Fingerprint(new { _sample.Configuration, reviewer = report?.ReviewerModel }) };
        }
    }

    public void Reply(AiNode node, int tokens, int cachedTokens, TimeSpan elapsed)
    {
        lock (_gate)
        {
            if (_closed) return;
            var row = Row(node);
            _usage[(node.Role, node.Model)] = row with { Replies = row.Replies + 1, Tokens = row.Tokens + tokens,
                CachedTokens = row.CachedTokens + cachedTokens, AnswerMs = row.AnswerMs + (long)elapsed.TotalMilliseconds };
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

    public string Save(long? answerMs)
    {
        lock (_gate)
        {
            _closed = true;
            // A clarified request has further input beyond its first brief. Never pair it with an uninterrupted run.
            return JsonSerializer.Serialize(_sample with { AnswerMs = answerMs, CaseKey = answerMs is null ? null : _sample.CaseKey,
                Usage = _usage.Values.OrderBy(r => r.Role).ThenBy(r => r.Model, StringComparer.Ordinal).ToList() });
        }
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));
    private static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
