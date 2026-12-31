using System.Globalization;
using System.Text;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

// Shared by live snapshots, history and the append-only transcript. Never parse terminal output to infer work.
public static class ThreadProgress
{
    public static bool IsFinal(ThreadStatus status) => status is ThreadStatus.Completed or ThreadStatus.Cancelled
        or ThreadStatus.Failed or ThreadStatus.AwaitingInput or ThreadStatus.RolledBack;

    public static string Duration(long milliseconds)
    {
        var seconds = Math.Max(0, milliseconds / 1000);
        return seconds < 60 ? $"{seconds}s" : seconds < 3600 ? $"{seconds / 60}m{seconds % 60:00}s"
            : $"{seconds / 3600}h{seconds / 60 % 60:00}m{seconds % 60:00}s";
    }

    public static ThreadProgressDto FromDetail(ThreadDetailDto detail) => detail.Progress ?? FromDetail(detail, null, true);

    internal static ThreadProgressDto FromDetail(ThreadDetailDto detail, ProgressState? state, bool enabled, int? changed = null)
    {
        var s = detail.Summary;
        var tasks = detail.Tasks.Where(t => t.Order >= 0).Select(t => TaskOf(t.TaskKey, t.FilePath, t.Status, t.StartedAt, t.CompletedAt)).ToArray();
        return Create(s.Id, s.ProjectName, s.Status, s.CreatedAt, s.CompletedAt, s.TotalMs, detail.PlanningMs,
            s.ExecutionWallMs, detail.VerificationMs, detail.TestingMs, detail.WrappingMs, tasks, detail.VerificationJson,
            detail.UnitTestJson, detail.TestingJson, state, enabled, changed);
    }

    internal static ProgressTaskDto TaskOf(string key, string file, ThreadTaskStatus status, DateTime? start, DateTime? end) =>
        new(SingleLine(key), SingleLine(file).Replace('\\', '/'), status, Utc(start), Utc(end), FinalReport.IsFixTask(key));

    internal static ThreadProgressDto Create(Guid id, string? project, ThreadStatus status, DateTime created, DateTime? completed,
        long? total, long? planning, long? execution, long? verification, long? testing, long? wrapping,
        IReadOnlyList<ProgressTaskDto> tasks, string? verificationJson, string? unitJson, string? testingJson, ProgressState? state, bool enabled,
        int? changed, ProgressMeasurements? measurements = null, bool history = false)
    {
        if (status == ThreadStatus.Executing && tasks.Any(t => t.Fix && t.Status == ThreadTaskStatus.Running)) status = ThreadStatus.Verifying;
        // An approval/retry can attach to the previous id before its first status write commits.
        if (state is not null && IsFinal(status) && state.IsStarting) status = ThreadStatus.Pending;
        var finished = IsFinal(status);
        var checks = VerificationReport.FromJson(verificationJson);
        var tests = UnitTestReport.FromJson(unitJson);
        var results = CheckSummary(checks, tests);
        var testingLabel = TestingReport.FromJson(testingJson) is { } run ? FinalReport.TestingLabel(run) : null;
        var rounds = checks?.Rounds.Count(r => r.FixTasks.Count > 0) ?? 0;
        if (rounds == 0 && tasks.Any(t => t.Fix))
            rounds = tasks.Where(t => t.Fix).Select(t => t.Key.Split('-')[0]).Distinct().Count();
        var planned = tasks.Count(t => !t.Fix);
        string? summary = null;
        if (finished)
        {
            var parts = new List<string>();
            var succeeded = tasks.Count(t => !t.Fix && t.Status == ThreadTaskStatus.Succeeded);
            if (planned > 0 && (succeeded != planned || changed is null))
                parts.Add(Lang.T($"{succeeded}/{planned} tugas berhasil", $"{succeeded}/{planned} tasks succeeded"));
            if (changed is > 0 || planned > 0 && changed == 0)
                parts.Add(Lang.T($"{changed} file berubah", changed == 1 ? "1 file changed" : $"{changed} files changed"));
            if (results is not null) parts.Add(results);
            else if (planned > 0 && status == ThreadStatus.Completed && verification is null)
                parts.Add(Lang.T("Verifikasi dilewati", "Verification skipped"));
            if (testingLabel is not null) parts.Add(testingLabel);
            if (parts.Count > 0)
            {
                if (total is { } ms) parts.Add(Duration(ms));
                summary = string.Join(" · ", parts);
            }
        }
        int? count = planned == 0 || status is ThreadStatus.Pending or ThreadStatus.Planning or ThreadStatus.AwaitingInput ? null : planned;
        var progress = new ThreadProgressDto(id, SingleLine(project ?? string.Empty), status, DateTime.SpecifyKind(created, DateTimeKind.Utc),
            finished ? Utc(completed) : null, finished ? total : null, planning, execution, verification, testing, wrapping,
            count, tasks, results, rounds, summary, state?.Snapshot(status), enabled)
        {
            Testing = testingLabel,
            RestoreWarnings = history && finished ? tests?.RestoreWarning?.History() : null
        };
        return measurements is null ? progress : progress with { Performance = measurements.Describe(progress, checks, tests) };
    }

    private static string? CheckSummary(VerificationReport? checks, UnitTestReport? tests)
    {
        if (checks is null && tests is null) return null;
        var parts = new List<string>();
        var last = checks?.Rounds.LastOrDefault();
        if (checks?.Rounds.LastOrDefault(r => r.Build is not null)?.Build is { } build)
            parts.Add(build.Status switch
            {
                "passed" => Lang.T("Build berhasil", "Build passed"),
                "failed" => Lang.T("Build gagal", "Build failed"),
                _ => Lang.T("Build tidak tuntas", "Build incomplete")
            });
        if (last?.Review is { } review && (!review.Approved || review.Error is not null || review.Issues.Count > 0))
            parts.Add(review.Issues.Count > 0 ? Lang.T($"{review.Issues.Count} temuan", $"{review.Issues.Count} findings") : Lang.T("Review tidak tuntas", "Review incomplete"));
        if (checks?.Outcome is VerificationReport.Failed) parts.Add(Lang.T("Verifikasi gagal", "Verification failed"));
        else if (checks?.Outcome is VerificationReport.Unverified) parts.Add(Lang.T("Verifikasi tidak tuntas", "Verification incomplete"));
        else if (checks is not null && parts.Count == 0) parts.Add(Lang.T("Verifikasi lulus", "Verification passed"));
        var round = tests?.Rounds.LastOrDefault() ?? last?.UnitTests;
        if (tests?.Outcome == UnitTestReport.Failed && round is not { Failed: > 0 })
            parts.Add(Lang.T("Unit test gagal", "Unit tests failed"));
        else if (round?.NotRunReason is not null || tests?.Outcome == UnitTestReport.Skipped)
            parts.Add(Lang.T("Unit test dilewati", "Unit tests skipped"));
        else if (round is null && tests?.Outcome == UnitTestReport.Passed)
            parts.Add(Lang.T("Unit test lulus", "Unit tests passed"));
        else if (round is not null)
        {
            if (round.Passed > 0) parts.Add(Lang.T($"{round.Passed} test lulus", $"{round.Passed} tests passed"));
            if (round.Failed > 0) parts.Add(Lang.T($"{round.Failed} test gagal", $"{round.Failed} tests failed"));
            if (round.Skipped > 0) parts.Add(Lang.T($"{round.Skipped} test dilewati", $"{round.Skipped} tests skipped"));
        }
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private static DateTime? Utc(DateTime? value) => value is { } time ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : null;

    private static string SingleLine(string value) => value.Any(char.IsControl)
        ? string.Concat(value.Where(c => !char.IsControl(c))) : value;

    public static IReadOnlyList<string> Timeline(IReadOnlyList<ProgressTaskDto> tasks, int width, DateTime now)
    {
        if (width <= 0 || tasks.Count == 0) return [];
        // Automatic fixes belong to verification, not to the relative time scale of the original plan.
        var visible = tasks.Where(t => !t.Fix && t.StartedAt.HasValue).ToArray();
        if (visible.Length == 0) return [];
        var first = visible.Min(t => t.StartedAt!.Value.Ticks);
        var last = visible.Max(t => End(t).Ticks);
        var keyWidth = Math.Min(visible.Max(t => Columns(t.Key)), Math.Max(1, width / 4));
        var barWidth = Math.Clamp(width - keyWidth - 20, 0, Math.Min(24, width / 3));
        var nameWidth = Math.Max(0, width - keyWidth - barWidth - (barWidth > 0 ? 4 : 1));
        var labels = FileLabels(visible);
        var result = new string[visible.Length];
        for (var i = 0; i < visible.Length; i++)
        {
            var task = visible[i];
            var key = Shorten(task.Key, keyWidth);
            var line = new StringBuilder(key).Append(' ', keyWidth - Columns(key));
            if (barWidth > 0)
            {
                var scale = (double)barWidth / Math.Max(1, last - first);
                var start = Math.Clamp((int)((task.StartedAt!.Value.Ticks - first) * scale), 0, barWidth - 1);
                var stop = Math.Clamp((int)Math.Ceiling((End(task).Ticks - first) * scale), start + 1, barWidth);
                line.Append("  ").Append(' ', start).Append('─', stop - start).Append(' ', barWidth - stop);
            }
            if (nameWidth > 0) line.Append(barWidth > 0 ? "  " : " ").Append(Shorten(labels[i], nameWidth));
            result[i] = line.ToString();
        }
        return result;

        DateTime End(ProgressTaskDto t) => t.CompletedAt ?? (t.Status == ThreadTaskStatus.Running ? now : t.StartedAt!.Value);
    }

    private static string[] FileLabels(ProgressTaskDto[] tasks)
    {
        var paths = tasks.Select(t => SingleLine(t.File).Replace('\\', '/')).ToArray();
        var names = paths.Select(p => p[(p.LastIndexOf('/') + 1)..]).ToArray();
        foreach (var group in Enumerable.Range(0, names.Length).GroupBy(i => names[i], StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() <= 1) continue;
            var distinct = group.Select(i => paths[i]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (distinct.Length <= 1) continue;
            foreach (var i in group)
            {
                var label = names[i];
                while (label.Length < paths[i].Length && distinct.Count(p => p.Equals(label, StringComparison.OrdinalIgnoreCase) || p.EndsWith("/" + label, StringComparison.OrdinalIgnoreCase)) > 1)
                {
                    var before = paths[i].Length - label.Length - 2;
                    label = paths[i][((before >= 0 ? paths[i].LastIndexOf('/', before) : -1) + 1)..];
                }
                names[i] = label;
            }
        }
        return names;
    }

    private static int CellWidth(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format ? 0
        : rune.Value is >= 0x1100 and <= 0x115f or >= 0x2e80 and <= 0xa4cf or >= 0xac00 and <= 0xd7a3 or >= 0xf900 and <= 0xfaff
            or >= 0xff01 and <= 0xff60 or >= 0x1f000 ? 2 : 1;

    private static int Columns(string value)
    {
        var width = 0;
        foreach (var rune in value.EnumerateRunes()) width += CellWidth(rune);
        return width;
    }

    private static string Shorten(string value, int width)
    {
        if (Columns(value) <= width) return value;
        if (width <= 1) return "…";
        var prefix = 0;
        var remaining = width - 1;
        foreach (var rune in value.EnumerateRunes())
        {
            if (CellWidth(rune) > remaining / 2) break;
            remaining -= CellWidth(rune);
            prefix += rune.Utf16SequenceLength;
            if (remaining * 2 <= width) break;
        }
        var suffix = value.Length;
        while (suffix > prefix && Rune.DecodeLastFromUtf16(value.AsSpan(0, suffix), out var rune, out var size) == System.Buffers.OperationStatus.Done)
        {
            if (CellWidth(rune) > remaining) break;
            remaining -= CellWidth(rune);
            suffix -= size;
        }
        return value[..prefix] + "…" + value[suffix..];
    }
}
