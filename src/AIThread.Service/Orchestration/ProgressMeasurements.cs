using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

// Only for an explicit, closed history. Stage clocks can overlap. Neither parallel executor time nor the
// unit-test baseline (which can run alongside planning) may be added to the thread's active clock.
internal sealed record ProgressMeasurements(long? ModelMs, long? ToolMs, long? QueueMs, int Nodes, int Retries,
    ThreadBenchmarkDto? Sample, IReadOnlyList<string> Patterns)
{
    internal ProgressPerformanceDto? Describe(ThreadProgressDto p, VerificationReport? checks, UnitTestReport? tests)
    {
        var metrics = new List<ProgressMetricDto>();
        var notes = new List<string>();
        var measured = Sample?.Workflow?.Performance;
        var model = Lang.T("Respons model", "Model response");
        var tools = Lang.T("Alat Planner", "Planner tools");
        var queue = Lang.T("Antrean Planner", "Planner queue");
        var unit = Lang.T("Unit test", "Unit tests");
        var review = Lang.T("Menunggu review", "Review wait");
        var fixes = Lang.T("Perbaikan", "Fixes");
        Add(ThreadStatus.Planning, model, ModelMs);
        Add(ThreadStatus.Planning, tools, ToolMs);
        Add(ThreadStatus.Planning, queue, QueueMs);
        if (measured is { RepeatedFileReads: > 0 } && measured.RepeatedFileReads < measured.FileReads)
            notes.Add(Lang.T($"Permintaan baca identik: {measured.RepeatedFileReads}/{measured.FileReads} (termasuk cache)",
                $"Repeated identical file requests: {measured.RepeatedFileReads}/{measured.FileReads} (including cache hits)"));

        var busy = Retries == 0 ? ActiveExecution(p.Tasks, Sample?.Workflow?.Steps) : null;
        Add(ThreadStatus.Executing, Lang.T("Tugas aktif", "Tasks active"), busy);
        if (Nodes > 0) metrics.Add(new(ThreadStatus.Executing, Lang.T($"Node yang dipakai: {Nodes}", $"Nodes used: {Nodes}")));
        if (Sample?.Workflow?.Steps is { Count: > 0 } steps)
        {
            // Sums over calls, never used as wall-time shares.
            Add(ThreadStatus.Executing, Lang.T("Antrean node (kumulatif)", "Node queue (cumulative)"),
                Sum(steps.Select(s => (long?)s.NodeWaitMs)));
            Add(ThreadStatus.Executing, Lang.T("Antrean backend (kumulatif)", "Backend queue (cumulative)"),
                Sum(steps.Select(s => (long?)s.BackendWaitMs)));
        }

        var build = Sum(checks?.Rounds.Select(r => r.Build?.DurationMs));
        // Both reports can contain the exact same rounds. UnitTestMs also includes baseline runs.
        var test = TestTime(tests?.Rounds) ?? TestTime(checks?.Rounds.Select(r => r.UnitTests));
        Add(ThreadStatus.Verifying, "Build", build);
        Add(ThreadStatus.Verifying, unit, test);
        Add(ThreadStatus.Verifying, review, measured?.ReviewWaitMs);
        Add(ThreadStatus.Verifying, fixes, measured?.FixMs);
        if (measured is { RepeatedBuilds: > 0 } && measured.RepeatedBuilds < measured.Builds)
            notes.Add(Lang.T($"Build ulang tanpa perubahan hasil tulis AIT: {measured.RepeatedBuilds}/{measured.Builds}",
                $"Rebuilds with unchanged AIT writes: {measured.RepeatedBuilds}/{measured.Builds}"));
        if (measured?.InitialTestingMs is { } initial && initial != p.TestingMs)
            Add(ThreadStatus.Testing, Lang.T("Pengujian awal", "Initial testing"), initial);

        if (p.TotalMs is { } total && total > 0 && Retries == 0)
        {
            // TestingMs on ThreadRun can include later retests. Only the original benchmark can isolate it.
            var verification = new Stage(Lang.T("Verifikasi", "Verification"), p.VerificationMs,
                ("Build", build), (unit, test), (review, measured?.ReviewWaitMs), (fixes, measured?.FixMs));
            Stage[] stages = [new("Planner", p.PlanningMs, (model, ModelMs), (tools, ToolMs), (queue, QueueMs)),
                busy is not null ? new(Lang.T("Tugas aktif", "Tasks active"), busy) : new(Lang.T("Tahap eksekusi", "Execution stage"), p.ExecutionMs), verification,
                new(Lang.T("Pengujian", "Testing"), measured?.InitialTestingMs), new(Lang.T("Jawaban", "Answer"), p.WrappingMs)];
            var longest = stages.MaxBy(s => s.Ms)!;
            var attributed = false;
            // Early execution may completely overlap planning. Even with that overlap, unmeasured time
            // must not be large enough to hide a longer stage.
            var covered = Math.Max(p.PlanningMs ?? 0, busy ?? p.ExecutionMs ?? 0) + (p.VerificationMs ?? 0)
                + (measured?.InitialTestingMs ?? 0) + (p.WrappingMs ?? 0);
            if (longest.Ms is > 0 && longest.Ms <= total && longest.Ms > total - covered && stages.Count(s => s.Ms == longest.Ms) == 1
                && (measured is not null || p.TestingMs is null || p.TestingMs < longest.Ms))
            {
                var (label, ms) = longest.Dominant(stages.Where(s => s != longest).Max(s => s.Ms) ?? 0);
                notes.Insert(0, Lang.T("Hambatan utama: ", "Bottleneck: ") + label + Share(ms, total));
                attributed = label == unit;
            }
            if (!attributed && test is > 0 && verification.Consistent && verification.Ms <= total)
                notes.Add(unit + Share(test.Value, total));
        }
        notes.AddRange(Patterns);
        return metrics.Count == 0 && notes.Count == 0 ? null : new(metrics, notes);

        void Add(ThreadStatus stage, string label, long? ms)
        {
            if (ms is >= 0) metrics.Add(new(stage, label, ms));
        }
    }

    private static string Share(long part, long total)
    {
        var percent = 100d * part / total;
        var text = percent < 1 ? "<1" : percent >= 99.5 && part < total ? ">99" : Math.Round(percent).ToString(Lang.Culture);
        return Lang.T($" · {text}% waktu aktif", $" · {text}% of active time");
    }

    // Attribute a stage to a component only if it accounts for a majority of that stage and the clocks fit.
    private sealed record Stage(string Label, long? Ms, params (string Label, long? Ms)[] Parts)
    {
        internal bool Consistent => Parts.All(p => p.Ms is not < 0) && Parts.Sum(p => (decimal)(p.Ms ?? 0)) <= Ms;

        internal (string, long) Dominant(long runnerUp)
        {
            if (Parts.Length > 0 && Consistent)
            {
                var top = Parts.MaxBy(p => p.Ms);
                if (top.Ms is { } ms && ms > Ms / 2 && ms > runnerUp) return (top.Label, ms);
            }
            return (Label, Ms!.Value);
        }
    }

    private static long? TestTime(IEnumerable<UnitTestRoundReport?>? rounds) =>
        Sum(rounds?.Select(r => r is { NotRunReason: null } ? (long?)r.DurationMs : null));

    private static long? Sum(IEnumerable<long?>? values)
    {
        if (values is null) return null;
        long sum = 0;
        foreach (var value in values)
        {
            if (value is not { } ms) continue;
            if (ms < 0 || ms > long.MaxValue - sum) return null;
            sum += ms;
        }
        return sum > 0 ? sum : null;
    }

    private static long? ActiveExecution(IReadOnlyList<ProgressTaskDto> tasks, IReadOnlyList<WorkflowStepDto>? steps)
    {
        var started = tasks.Where(t => !t.Fix && t.StartedAt.HasValue);
        if (steps is { Count: > 0 })
        {
            var keys = steps.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (started.All(t => keys.Contains(t.Key)))
                return Union(steps.Where(s => s.Decision != "skipped").Select(s => (s.StartMs, s.EndMs)));
        }
        if (started.Any(t => !t.CompletedAt.HasValue)) return null;
        var ticks = Union(started.Select(t => (t.StartedAt!.Value.Ticks, t.CompletedAt!.Value.Ticks)));
        return ticks / TimeSpan.TicksPerMillisecond;
    }

    // Collapse overlaps and exclude gaps when the planner had not released another batch yet.
    private static long? Union(IEnumerable<(long Start, long End)> intervals)
    {
        long active = 0, until = 0;
        foreach (var (start, end) in intervals.OrderBy(t => t.Start))
        {
            if (start < 0 || end < start) return null;
            if (end <= until) continue;
            active += end - Math.Max(start, until);
            until = end;
        }
        return active > 0 ? active : null;
    }
}
