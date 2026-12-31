using System.Text.Json;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

// A compact, allow-listed verdict shared by the change log and the wiki. Never copy report bodies,
// HTTP exchanges, account names, test values or build output into long-lived knowledge.
internal sealed record ChangeEvidence(int Tasks, int Succeeded, bool RolledBack, string Verification, string Build,
    string Review, string UnitTests, string Testing, string TestLevel)
{
    private const string Unknown = "unknown";
    private const string NotRun = "not_run";
    private const string Interrupted = "interrupted";

    public static bool HasPassingCheck(VerificationReport? report) =>
        report is { Outcome: VerificationReport.Passed, Rounds.Count: > 0 } &&
        report.Rounds.LastOrDefault(r => r?.Build is not null)?.Build is not { Status: not "passed" } &&
        report.Rounds[^1] is not { Review.Error: not null } &&
        report.Rounds[^1] is { Build.Status: "passed" } or { Review: { Approved: true, Error: null } } or { UnitTests.Passed: > 0 };

    public static ChangeEvidence From(IEnumerable<(string Key, ThreadTaskStatus Status)> tasks, bool rolledBack,
        string? verificationJson, long? verificationMs, string? unitTestJson, long? unitTestMs, string? testingJson, long? testingMs)
    {
        int count = 0, succeeded = 0;
        foreach (var (key, status) in tasks)
        {
            if (FinalReport.IsFixTask(key)) continue;
            count++;
            if (status == ThreadTaskStatus.Succeeded) succeeded++;
        }

        var report = VerificationReport.FromJson(verificationJson);
        var units = UnitTestReport.FromJson(unitTestJson);
        var app = TestingReport.FromJson(testingJson);
        var build = report?.Rounds?.LastOrDefault(r => r?.Build is not null)?.Build;
        var review = report?.Rounds?.LastOrDefault()?.Review;
        return new ChangeEvidence(count, succeeded, rolledBack,
            report is null ? Missing(verificationJson, verificationMs) : report.Outcome == VerificationReport.Failed ? VerificationReport.Failed
                : HasPassingCheck(report) ? VerificationReport.Passed : VerificationReport.Unverified,
            build?.Status switch { "passed" or "failed" or "locked" or "timeout" or "error" => build.Status, null => NotRun, _ => Unknown },
            review switch { null => NotRun, { Error: not null } => "error", { Approved: true } => "approved", _ => "rejected" },
            units?.Outcome switch { "passed" or "failed" or "skipped" => units.Outcome, UnitTestReport.RestoreOnly => NotRun, _ => Missing(unitTestJson, unitTestMs) },
            app?.Outcome switch { "passed" or "failed" or "skipped" or "blocked" => app.Outcome, _ => Missing(testingJson, testingMs) },
            app?.Level switch { TestPlan.Api or TestPlan.Ui => app.Level, _ => TestPlan.None });

        static string Missing(string? json, long? elapsed) => json is not null ? Unknown : elapsed is not null ? Interrupted : NotRun;
    }

    public bool Partial => Succeeded < Tasks;
    public bool Failed => Verification == "failed" || Build == "failed" || Review == "rejected" || UnitTests == "failed" || Testing == "failed";
    public bool NeedsConfirmation => RolledBack || Partial || Failed || Testing is "blocked" or Interrupted or Unknown ||
        UnitTests is Interrupted or Unknown || Tasks > 0 && Verification != VerificationReport.Passed;

    public string ForModel() => JsonSerializer.Serialize(new
    {
        tasks = Tasks, succeeded = Succeeded, rolledBack = RolledBack, verification = Verification, build = Build,
        review = Review, unitTests = UnitTests, testing = Testing, testLevel = TestLevel, needsConfirmation = NeedsConfirmation
    });

    // The entry's language follows the request, the wiki's follows the page, not the machine reading it.
    public string Qualification()
    {
        if (RolledBack) return Lang.T("Perubahan sudah dibatalkan.", "Changes rolled back.");
        var progress = Partial ? Lang.T($"Perubahan parsial: {Succeeded}/{Tasks} tugas berhasil. ", $"Partial change: {Succeeded}/{Tasks} tasks succeeded. ") : "";
        var checks = Failed ? Lang.T("Ada pemeriksaan yang gagal.", "A check failed.")
            : Verification == Interrupted || Testing == Interrupted || UnitTests == Interrupted ? Lang.T("Pemeriksaan terhenti.", "Checks interrupted.")
            : Testing == TestingReport.Blocked ? Lang.T("Pengujian aplikasi terhambat.", "Application testing blocked.")
            : Verification == NotRun && UnitTests is NotRun or "skipped" && Testing is NotRun or "skipped"
                ? Lang.T("Belum diuji.", "Not tested.")
                : Lang.T("Belum terverifikasi sepenuhnya.", "Not fully verified.");
        return progress + checks;
    }
}
