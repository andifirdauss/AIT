using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class TesterAgent
{
    private async Task<string> RunToolAsync(ToolCall call, TestRun run, ThreadRecorder recorder, ClientProgress progress, CancellationToken cancellationToken)
    {
        var available = TesterTools.Available(run.Test.Level, canSwitchUser: CanSwitchUser(run), databases: run.Databases.Count > 0);
        if (!available.Contains(call.Name))
            return $"Error: tool '{call.Name}' is not available. Available: {string.Join(", ", available)}, {TesterTools.ReportTest}.";

        var args = PlannerToolRunner.ParseArguments(call.Arguments, out var error);
        if (args is null) return error!.Output;

        // The progress and the log show the placeholders; only the tool gets the real values.
        var detail = Diagnostics.DiagnosticText.Mask(Describe(call.Name, args, run.Test.BaseUrl!));
        recorder.TesterActivity(call.Name, detail);
        if (run.Login is { } login) args = (JsonObject)Fill(args, login)!;
        // Remembered values are not secret; the progress keeps showing their placeholders like the model wrote them.
        if (run.Report.Values.Count > 0 && call.Name != TesterTools.Remember) args = (JsonObject)FillValues(args, run.Report.Values)!;
        // A token the app returned earlier reached the model as a placeholder; the request gets the real one.
        if (!PlannerTools.DatabaseReads.Contains(call.Name)) secrets.RestoreJson(args);
        recorder.Log(ActivityLevel.Debug, $"Tester → {call.Name} {detail}");
        recorder.Activity(call.Name switch
        {
            TesterTools.SwitchUser => Lang.T("Mengganti akun uji", "Switching test accounts"),
            TesterTools.HttpRequest => Lang.T("Menguji API", "Testing the API"),
            _ when TesterTools.Browser.Contains(call.Name) => Lang.T("Menguji antarmuka", "Testing the interface"),
            _ => Lang.T("Memeriksa hasil pengujian", "Checking test results")
        });

        try
        {
            return run.Mask(call.Name switch
            {
                TesterTools.HttpRequest => await HttpRequestAsync(args, run, recorder, cancellationToken),
                TesterTools.SwitchUser => await SwitchUserAsync(args, run, recorder),
                TesterTools.Remember => Remember(args, run, recorder),
                PlannerTools.ListDatabases or PlannerTools.ListDatabaseTables or PlannerTools.DescribeTable or PlannerTools.ProfileDatabaseColumn or PlannerTools.QueryDatabase
                    => await DatabaseAsync(call.Name, args, run, cancellationToken),
                _ => await TimedBrowserAsync(call.Name, args, run, progress, cancellationToken)
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = run.Mask(ex.Message);
            recorder.Log(ActivityLevel.Warning, Lang.T($"Tester: {call.Name} gagal: {message}", $"Tester: {call.Name} failed: {message}"));
            return $"Error: {message}";
        }
    }
}
