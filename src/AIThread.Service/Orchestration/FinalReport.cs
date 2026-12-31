using System.Globalization;
using System.Text.RegularExpressions;
using System.Text;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

// Facts from the run, independent of the wrapper: outcomes, remaining problems and requested payloads.
public static partial class FinalReport
{
    private const int MaxAttentionErrors = 10;

    // API output in the answer: the first requests, each body cut to a readable size; the thread page keeps more.
    private const int MaxReportedRequests = 5;
    private const int MaxReportedBodyLines = 30;
    private const int MaxReportedBodyChars = 2_000;
    private const int MaxReportedBrowserErrors = 5;

    // Unit tests that still need attention, each detail cut short.
    private const int MaxReportedUnitTests = 10;
    private const int MaxUnitTestDetailChars = 200;

    // Only the final verdict matters. A failed build or finding that a later round resolved is history,
    // not an outstanding failure. Planned tasks can be retried; automatic fixes cannot.
    public static string Status(ExecutionSummary execution, VerificationReport? verification, int changedFiles, long elapsedMs,
        TestingReport? testing = null, UnitTestReport? unitTests = null, bool retryHint = false, bool testsSkipped = false)
    {
        var failedTasks = execution.Results.Where(t => t.Status != ThreadTaskStatus.Succeeded && !IsFixTask(t.TaskKey)).ToList();
        var failed = execution.Results.All(t => t.Status != ThreadTaskStatus.Succeeded);
        var partial = failedTasks.Count > 0 || verification?.Outcome == VerificationReport.Failed
            || testing?.Outcome is TestingReport.Failed or TestingReport.Blocked || unitTests?.Outcome == UnitTestReport.Failed;
        var parts = new List<string>();
        if (failed) parts.Add(Lang.T("**Gagal**", "**Failed**"));
        else if (partial) parts.Add(Lang.T("**Selesai sebagian**", "**Partly completed**"));
        parts.Add(Lang.T($"{changedFiles} file berubah", changedFiles == 1 ? "1 file changed" : $"{changedFiles} files changed"));

        var build = verification?.Rounds.LastOrDefault(r => r.Build is not null)?.Build;
        var last = verification?.Rounds.LastOrDefault();
        if (verification is null) parts.Add(Lang.T("verifikasi dilewati", "verification skipped"));
        else
        {
            if (build is not null) parts.Add(BuildLabel(build));
            if (last?.Review is { } review) parts.Add(ReviewLabel(review));
            if (verification.Outcome == VerificationReport.Unverified) parts.Add(Lang.T("verifikasi belum tuntas", "verification incomplete"));
            if (verification.Outcome == VerificationReport.Failed && build?.Status != "failed" && last?.Review?.Issues.Count is not > 0 && unitTests?.Outcome != UnitTestReport.Failed)
                parts.Add(Lang.T("verifikasi gagal", "verification failed"));
        }
        if (testsSkipped) parts.Add(Lang.T("tes dilewati sesuai permintaan", "tests skipped as requested"));
        else if (last?.UnitTests?.NotRunReason is not null) parts.Add(Lang.T("unit test dilewati", "unit tests skipped"));
        else if (unitTests is not null) parts.Add(UnitTestLabel(unitTests));
        if (testing is not null) parts.Add(TestingLabel(testing));
        parts.Add(ThreadProgress.Duration(elapsedMs));
        var builder = new StringBuilder(string.Join(" · ", parts));
        foreach (var task in failedTasks)
        {
            var label = task.Status == ThreadTaskStatus.Skipped ? Lang.T("Dilewati", "Skipped") : Lang.T("Gagal", "Failed");
            builder.Append($"\n- {label}: **{task.TaskKey}** {Code(task.File)}");
            if (!string.IsNullOrWhiteSpace(task.Error)) builder.Append(": ").Append(OneLine(task.Error));
        }
        if (verification?.Reason is { } reason) builder.Append("\n- ").Append(OneLine(reason));
        if (build is { Status: "failed" or "error" or "timeout" })
        {
            foreach (var error in build.Errors.Take(MaxAttentionErrors)) builder.Append("\n- Build: ").Append(Code(OneLine(error)));
            if (build.Errors.Count == 0 && !string.IsNullOrWhiteSpace(build.Headline)) builder.Append("\n- ").Append(OneLine(build.Headline));
        }
        if (last?.Review is { Error: null } reviewed)
            foreach (var issue in reviewed.Issues) builder.Append($"\n- {Code(issue.File)}: {OneLine(issue.Problem)}");
        if (last?.UnitTests?.NotRunReason is { } skipped) builder.Append("\n- ").Append(OneLine(skipped));
        if (verification?.Outcome == VerificationReport.Failed && last is not null)
            foreach (var task in execution.Results.Where(t => t.Status != ThreadTaskStatus.Succeeded && last.FixTasks.Contains(t.TaskKey)))
                builder.Append(Lang.T($"\n- Perbaikan {Code(task.File)} gagal", $"\n- Fix failed for {Code(task.File)}"))
                    .Append(task.Error is null ? string.Empty : ": " + OneLine(task.Error));
        if (retryHint && failedTasks.Count > 0)
            builder.Append("\n\n").Append(RetryReply.Hint(failedTasks.Count));
        return builder.ToString();
    }

    // Follow-up actions and their outcomes are part of the answer, not progress.
    private static string? FollowUps(TestingReport report)
    {
        if (report.FollowUps.Count == 0) return null;
        var builder = new StringBuilder(Lang.T("\n**Test lanjutan yang disarankan**\n\n", "\n**Suggested follow-up tests**\n\n"));
        foreach (var followUp in report.FollowUps)
        {
            builder.Append($"{followUp.Number}. **{OneLine(followUp.Title)}**");
            if (followUp.Why is not null) builder.Append(" — ").Append(OneLine(followUp.Why));
            var actors = followUp.Scenarios.Select(s => s.Actor).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (actors.Count > 0) builder.Append(" · ").Append(string.Join(", ", actors.Select(Code)));
            if (followUp.LastRun is { } run) builder.Append(" · ").Append(TestingLabel(run));
            builder.Append('\n');
            if (followUp.Needs is not null) builder.Append(Lang.T("   Perlu: ", "   Needs: ")).Append(OneLine(followUp.Needs)).Append('\n');
        }
        builder.Append(Lang.T($"\nJalankan dengan membalas `jalankan test lanjutan <nomor>` (mis. `jalankan test lanjutan {report.FollowUps[0].Number}`), ", $"\nRun one by replying `run follow-up test <number>` (e.g. `run follow-up test {report.FollowUps[0].Number}`), ") +
                       Lang.T("atau tombol di halaman thread. Untuk menentukan sendiri akun tiap peran dan nilai form, balas ", "or with the button on the thread page. To choose the account of each role and the form values yourself, reply ") +
                       Lang.T($"`buat skenario test lanjutan {report.FollowUps[0].Number}`: AIT membuat file Excel di `.aithread/testing/` untuk diisi. ", $"`create scenario for follow-up test {report.FollowUps[0].Number}`: AIT creates an Excel file in `.aithread/testing/` to fill in. ") +
                       Lang.T("Test lanjutan membuat data sungguhan seperti testing biasa.\n", "Follow-up tests create real data like regular testing.\n"));
        return builder.ToString();
    }

    public static string Testing(TestingReport report)
    {
        var builder = new StringBuilder("\n\n**Testing**");
        if (report.Outcome == TestingReport.Skipped)
            return builder.Append(Lang.T(" dilewati", " skipped")).Append(report.Summary is null ? string.Empty : $" — {OneLine(report.Summary)}").ToString();

        builder.Append(report.Level == TestPlan.Ui ? " · UI" : " · API");
        if (report.BaseUrl is not null) builder.Append(" · ").Append(Code(report.BaseUrl));
        if (report.Browser is not null) builder.Append(" · ").Append(report.Browser);
        if (report.LoginUser is not null) builder.Append(" · login ").Append(Code(report.LoginUser));
        if (report.Accounts.Count > 0) builder.Append(Lang.T(" · akun ", " · accounts ")).Append(string.Join(", ", report.Accounts.Select(Code)));
        if (report.AppStarted is not null) builder.Append(Lang.T(" · dijalankan AIT ", " · started by AIT ")).Append(Code(report.AppStarted));
        builder.Append('\n');
        if (report.DefaultDevPassword)
            builder.Append(Lang.T($"\nLogin akun uji memakai password dev bawaan {Code(TestingSettings.DefaultDevPassword)}. Bila aplikasi memakai password lain di dev, isi di Proyek > Detail → Akun uji.\n", $"\nTest accounts log in with the default dev password {Code(TestingSettings.DefaultDevPassword)}. If the application uses another password in dev, set it in Project > Detail → Test accounts.\n"));
        if (report.Error is not null)
        {
            // The URL the sentence starts with and the command AIT tried as code; the command holds the URL too, so only
            // the first occurrence of the URL is replaced.
            var error = OneLine(report.Error);
            var at = report.BaseUrl is null ? -1 : error.IndexOf(report.BaseUrl, StringComparison.Ordinal);
            if (at >= 0) error = error[..at] + Code(report.BaseUrl!) + error[(at + report.BaseUrl!.Length)..];
            if (report.AppCommand is not null) error = error.Replace(report.AppCommand, Code(report.AppCommand));
            builder.Append(Lang.T("\nPeringatan: ", "\nWarning: ")).Append(error).Append('\n');
        }
        if (!string.IsNullOrWhiteSpace(report.AppOutput)) builder.Append(Lang.T("\n**Output aplikasi**\n", "\n**Application output**\n")).Append(CodeBlock(report.AppOutput, "text"));
        if (report.Summary is not null) builder.Append(Lang.T("\n**Catatan Tester:** ", "\n**Tester notes:** ")).Append(OneLine(report.Summary)).Append('\n');

        if (report.Scenarios.Count > 0)
        {
            builder.Append('\n');
            foreach (var scenario in report.Scenarios)
            {
                var label = scenario.Status switch
                {
                    TestingReport.Passed => "OK:",
                    TestingReport.Failed => Lang.T("Gagal:", "Failed:"),
                    _ => Lang.T("Terhalang:", "Blocked:")
                };
                builder.Append($"- {label} **{OneLine(scenario.Title)}**");
                if (scenario.Actor is not null) builder.Append(" (").Append(Code(scenario.Actor)).Append(')');
                // A scenario that could not run because of the whole test says so in the line above already.
                if (!string.IsNullOrWhiteSpace(scenario.Details) && scenario.Details != report.Error) builder.Append(" — ").Append(OneLine(scenario.Details));
                builder.Append('\n');
            }
        }

        if (report.BrowserErrors.Count > 0)
        {
            builder.Append(Lang.T("\n**Error di browser**\n", "\n**Browser errors**\n"));
            foreach (var error in report.BrowserErrors.Take(MaxReportedBrowserErrors)) builder.Append("- ").Append(Code(error)).Append('\n');
            if (report.BrowserErrors.Count > MaxReportedBrowserErrors) builder.Append(Lang.T($"- … {report.BrowserErrors.Count - MaxReportedBrowserErrors} lainnya\n", $"- … {report.BrowserErrors.Count - MaxReportedBrowserErrors} more\n"));
        }
        if (report.ExpectedBrowserResponses is { Count: > 0 } expected)
        {
            builder.Append(Lang.T("\n**Respons browser yang diharapkan**\n", "\n**Expected browser responses**\n"));
            foreach (var response in expected.Take(MaxReportedBrowserErrors)) builder.Append("- ").Append(Code(response)).Append('\n');
        }

        if (report.Requests.Count > 0)
        {
            builder.Append("\n**Output API**\n");
            foreach (var request in report.Requests.Take(MaxReportedRequests))
            {
                var path = Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) ? uri.PathAndQuery : request.Url;
                builder.Append('\n').Append(Code($"{request.Method} {path}")).Append(" → ");
                if (request.Error is not null)
                {
                    builder.Append(Lang.T("Gagal: ", "Failed: ")).Append(OneLine(request.Error)).Append('\n');
                    continue;
                }
                builder.Append($"**{request.Status} {request.Reason}** · {request.DurationMs} ms");
                if (request.Location is not null) builder.Append(" · Location ").Append(Code(request.Location));
                builder.Append('\n');
                if (!string.IsNullOrWhiteSpace(request.ResponseBody))
                    builder.Append(CodeBlock(request.ResponseBody, request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true ? "json" : "text"));
            }
            if (report.Requests.Count > MaxReportedRequests)
                builder.Append(Lang.T($"\n… {report.Requests.Count - MaxReportedRequests} request lain ada di halaman thread.\n", $"\n… {report.Requests.Count - MaxReportedRequests} more requests are on the thread page.\n"));
        }

        if (FollowUps(report) is { } followUps) builder.Append(followUps);

        // Last, so the question is what the developer reads at the end of the answer.
        if (report.LoginNeeded is not null)
        {
            builder.Append(Lang.T("\n**Tester butuh login** — ", "\n**Tester needs a login** — ")).Append(OneLine(report.LoginNeeded));
            if (report.LoginUrl is not null) builder.Append(" (").Append(Code(report.LoginUrl)).Append(')');
            builder.Append("\n\n").Append(report.AskedLogin && report.LoginKind == TestingReport.LoginKindDevPassword
                ? Lang.T("Password dev project ditolak aplikasi. Balas pesan ini dengan `password dev <nilai>`: AIT menyimpannya sebagai password dev project ", "The application rejected the project dev password. Reply to this message with `dev password <value>`: AIT stores it as the project dev password ") +
                  Lang.T("(terlihat oleh semua developer project, jadi hanya untuk password bypass di dev) lalu menjalankan testing lagi. ", "(visible to every developer of the project, so only for a bypass password in dev) and runs the testing again. ") +
                  Lang.T("Untuk password asli, balas `login <username> <password>` (hanya untuk sesi ini, tidak disimpan).\n", "For a real password, reply `login <username> <password>` (this session only, not stored).\n")
                : report.AskedLogin
                ? Lang.T("Balas pesan ini dengan `login <username> <password>` (akun uji) untuk menjalankan testing lagi dengan akun itu. ", "Reply to this message with `login <username> <password>` (a test account) to run the testing again with that account. ") +
                  Lang.T("AIT tidak menyimpannya ke disk dan tidak mengirim password ke model (tester hanya melihat `{{password}}`); ", "AIT does not store it on disk and never sends the password to a model (the tester only sees `{{password}}`); ") +
                  Lang.T("login diingat selama sesi chat ini agar tidak ditanya ulang. Password tetap tercatat di riwayat chat Anda, jadi pakai akun uji.\n", "the login is remembered for this chat session so you are not asked again. The password stays in your chat history, so use a test account.\n")
                : Lang.T("Jalankan lagi lewat **Ulangi testing** di detail thread dan isi username & password di sana.\n", "Run it again with **Test again** in the thread detail and fill in the username & password there.\n"));
        }
        return builder.ToString().TrimEnd('\n');
    }

    public static string TestOnlyStatus(UnitTestReport? unitTests, TestingReport? testing, long elapsedMs)
    {
        var parts = new List<string> { Lang.T("Tanpa perubahan kode", "No code change") };
        if (unitTests is not null) parts.Add(UnitTestLabel(unitTests));
        if (testing is not null) parts.Add(TestingLabel(testing));
        parts.Add(ThreadProgress.Duration(elapsedMs));
        return string.Join(" · ", parts);
    }

    public static string UnitTests(UnitTestReport report)
    {
        var listed = report.Tests.Where(t => t.Verdict is not (UnitTestReportItem.Ok or UnitTestReportItem.Retired or UnitTestReportItem.Fixed))
            .OrderByDescending(t => t.IsProblem || t.Verdict == UnitTestReportItem.Failing).ToList();
        if (listed.Count == 0 && report.Restored.Count == 0 && report.Notes.Count == report.AnnouncedNotes && !report.Tests.Any(t => t.Verdict == UnitTestReportItem.Retired))
            return string.Empty;
        var builder = new StringBuilder("\n\n**Unit test**\n");
        foreach (var test in listed.Take(MaxReportedUnitTests))
        {
            builder.Append($"- **{test.Number}** {OneLine(test.Title)} — {UnitTestVerdictLabel(test)}");
            var detail = test.SkipReason ?? test.Message;
            if (!string.IsNullOrWhiteSpace(detail)) builder.Append(": ").Append(Code(Clip(OneLine(detail), MaxUnitTestDetailChars)));
            builder.Append('\n');
        }
        if (listed.Count > MaxReportedUnitTests) builder.Append(Lang.T($"- … {listed.Count - MaxReportedUnitTests} lainnya ada di halaman thread\n", $"- … {listed.Count - MaxReportedUnitTests} more are on the thread page\n"));
        foreach (var retired in report.Tests.Where(t => t.Verdict == UnitTestReportItem.Retired))
            builder.Append($"- **{retired.Number}** {OneLine(retired.Title)} — ").Append(Lang.T("ditandai obsolete, menunggu konfirmasi hapus di Proyek > Detail\n", "marked obsolete, waiting for the deletion to be confirmed in Project > Detail\n"));
        foreach (var restored in report.Restored.Take(MaxReportedUnitTests))
            builder.Append($"- **{restored.Number}** {Code(restored.File)} — {UnitTestStage.RestoreLabel(restored)}\n");
        foreach (var note in report.Notes.Skip(report.AnnouncedNotes)) builder.Append("- ").Append(OneLine(note)).Append('\n');
        return builder.ToString().TrimEnd('\n');
    }

    // Do not count an existing failure or an environment skip as a passing test.
    public static string UnitTestLabel(UnitTestReport report)
    {
        var passed = report.Tests.Count(t => t.After == "passed");
        var failed = report.Tests.Count(t => t.IsProblem || t.Verdict == UnitTestReportItem.Failing);
        var existing = report.Count(UnitTestReportItem.Preexisting);
        var skipped = report.Tests.Count(t => t.Verdict is UnitTestReportItem.SkippedVerdict or UnitTestReportItem.NotFound or UnitTestReportItem.Missing);
        if (failed + existing + skipped == 0)
            return passed == 0 ? Lang.T("unit test dilewati", "unit tests skipped") : Lang.T($"unit test lolos ({passed})", $"unit tests passed ({passed})");
        var counts = new List<string>();
        if (passed > 0) counts.Add(Lang.T($"{passed} lolos", $"{passed} passed"));
        if (failed > 0) counts.Add(Lang.T($"{failed} gagal", $"{failed} failed"));
        if (existing > 0) counts.Add(Lang.T($"{existing} sudah gagal sebelumnya", $"{existing} already failing"));
        if (skipped > 0) counts.Add(Lang.T($"{skipped} dilewati", $"{skipped} skipped"));
        return Lang.T("unit test: ", "unit tests: ") + string.Join(", ", counts);
    }

    private static string UnitTestVerdictLabel(UnitTestReportItem test) => test.Verdict switch
    {
        UnitTestReportItem.Regression => Lang.T("lolos sebelum perubahan, sekarang gagal", "passed before the change, fails now"),
        UnitTestReportItem.FailedWithoutBaseline => Lang.T("gagal sesudah perubahan; baseline tidak diketahui", "fails after the change; baseline unknown"),
        UnitTestReportItem.NewFailing => Lang.T("test baru gagal", "new test fails"),
        UnitTestReportItem.Failing => Lang.T("gagal", "failed"),
        UnitTestReportItem.Preexisting => Lang.T("sudah gagal sebelum perubahan (bukan karena perubahan ini)", "already failing before the change (not because of this change)"),
        UnitTestReportItem.Flaky => Lang.T("tidak stabil", "flaky"),
        UnitTestReportItem.NotFound => Lang.T("tidak dilaporkan runner", "not reported by the runner"),
        UnitTestReportItem.Missing => Lang.T("test baru tidak ditemukan di file-nya", "new test not found in its file"),
        _ => Lang.T("dilewati", "skipped")
    };

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    // "testing lolos", "testing: 1 gagal", ... for the status line.
    public static string TestingLabel(TestingReport report) => report.LoginNeeded is not null ? Lang.T("testing menunggu login", "testing waits for a login") : report.Outcome switch
    {
        TestingReport.Passed => report.Count(TestingReport.Blocked) == 0 ? Lang.T("testing lolos", "testing passed") : Lang.T($"testing lolos ({report.Count(TestingReport.Blocked)} tidak bisa dicek)", $"testing passed ({report.Count(TestingReport.Blocked)} could not be checked)"),
        TestingReport.Failed => Lang.T($"testing: {report.Count(TestingReport.Failed)} gagal", $"testing: {report.Count(TestingReport.Failed)} failed"),
        TestingReport.Skipped => Lang.T("testing dilewati", "testing skipped"),
        _ => Lang.T("testing tidak bisa dijalankan", "testing could not run")
    };

    // A body in a fenced block, cut to MaxReportedBodyLines/Chars; the fence is longer than any backtick run inside.
    private static string CodeBlock(string body, string language)
    {
        var lines = body.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var text = string.Join('\n', lines.Take(MaxReportedBodyLines));
        var cut = lines.Length > MaxReportedBodyLines || text.Length > MaxReportedBodyChars;
        if (text.Length > MaxReportedBodyChars) text = text[..MaxReportedBodyChars];
        if (cut) text += "\n…";
        var longest = 0;
        for (int i = 0, run = 0; i < text.Length; i++)
        {
            run = text[i] == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        var fence = new string('`', Math.Max(3, longest + 1));
        return $"{fence}{language}\n{text}\n{fence}\n";
    }

    internal static string BusinessMemory(InvestigationLog investigation)
    {
        if (investigation.WikiReads.Count == 0 && investigation.WikiReadFailures.Count == 0) return string.Empty;
        var output = new StringBuilder("\n\n**").Append(Lang.T("Sumber Business Memory yang dibaca", "Business Memory sources read")).Append("**\n");
        foreach (var source in investigation.WikiReads)
        {
            var scope = source.Environment is { } environment && source.Ref is { } gitRef
                ? $"{Code(OneLine(environment))} ({Code(OneLine(gitRef))})"
                : Lang.T("wiki kerja", "working wiki");
            output.Append("- ").Append(Code(OneLine(source.Title))).Append($" · v{source.Version} · {scope} · `{source.PageId}`\n");
        }
        foreach (var failure in investigation.WikiReadFailures)
            output.Append("- ").Append(Lang.T("Tidak terbaca: ", "Not read: ")).Append(failure switch
            {
                WikiReadFailure.InvalidEnvironment => Lang.T("format environment tidak valid.", "invalid environment format."),
                WikiReadFailure.MissingIds => Lang.T("tidak ada ID memori yang valid.", "no valid memory IDs."),
                WikiReadFailure.NoReadableMemory => Lang.T("sebagian atau semua ID tidak tersedia untuk proyek ini.", "some or all IDs were unavailable for this project."),
                WikiReadFailure.UnknownEnvironment => Lang.T("environment tidak dikenal atau ambigu; wiki kerja tidak dipakai sebagai pengganti.", "unknown or ambiguous environment; no fallback to the working wiki."),
                WikiReadFailure.MissingRef => Lang.T("ref Git environment tidak ditemukan.", "the environment's Git ref was not found."),
                WikiReadFailure.NoEligibleRevision => Lang.T("tidak ada revisi wiki yang memenuhi syarat untuk sebagian atau semua ID pada ref itu.", "no eligible wiki revision for some or all IDs on that ref."),
                _ => Lang.T("layanan wiki environment tidak bisa dibaca.", "the environment wiki could not be read.")
            }).Append('\n');
        return output.ToString();
    }


    public static string Duration(TimeSpan elapsed) => elapsed.TotalSeconds < 60
        ? $"{elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s"
        : $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds:00}s";

    public static string Tokens(long tokens) => tokens switch
    {
        >= 1_000_000 => $"{(tokens / 1_000_000.0).ToString("0.0", CultureInfo.InvariantCulture)}M",
        >= 1_000 => $"{(tokens / 1_000.0).ToString("0.0", CultureInfo.InvariantCulture)}k",
        _ => tokens.ToString(CultureInfo.InvariantCulture)
    };

    public static bool IsFixTask(string taskKey) => FixTaskId().IsMatch(taskKey);

    private static string BuildLabel(BuildRoundReport build) => build.Status switch
    {
        "passed" => Lang.T("build lolos", "build passed"),
        "skipped" => Lang.T("build dilewati", "build skipped"),
        "locked" => Lang.T("build belum tuntas (output terkunci)", "build incomplete (output locked)"),
        "timeout" => Lang.T("build melewati batas waktu", "build timed out"),
        "error" => Lang.T("build tidak bisa dijalankan", "build could not run"),
        _ when build.ErrorCount == 0 => Lang.T("build gagal", "build failed"),
        _ => Lang.T($"build gagal ({build.ErrorCount} error)", build.ErrorCount == 1 ? "build failed (1 error)" : $"build failed ({build.ErrorCount} errors)")
    };

    private static string ReviewLabel(ReviewRoundReport review) =>
        review.Error is not null ? Lang.T("reviewer tidak memberi hasil", "the reviewer gave no result")
        : review.Approved && review.Issues.Count == 0 ? Lang.T("reviewer setuju", "reviewer approved")
        : review.Issues.Count == 0 ? Lang.T("review belum disetujui", "review not approved")
        : Lang.T($"review: {review.Issues.Count} masalah", review.Issues.Count == 1 ? "review: 1 issue" : $"review: {review.Issues.Count} issues");

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    // Inline code that survives backticks and table pipes in the text.
    private static string Code(string text) => $"`{text.Replace('`', '\'').Replace("|", "\\|")}`";

    [GeneratedRegex(@"^V\d+-\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex FixTaskId();
}
