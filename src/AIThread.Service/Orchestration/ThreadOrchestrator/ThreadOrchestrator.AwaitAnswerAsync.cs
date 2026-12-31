using System.Diagnostics;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // The planner asked the developer something: the question is the reply, and the thread waits for the next prompt of
    // the session. The database is updated before the question is registered, so an instant answer finds it waiting.
    private async Task<ThreadResult> AwaitAnswerAsync(
        ThreadRecorder recorder,
        ClientProgress progress,
        ProjectContext project,
        ThreadRequest request,
        PlanningResult planning,
        PlannerPause pause,
        UnitTestSession? unitTests,
        Stopwatch planClock,
        Stopwatch total,
        CancellationToken cancellationToken)
    {
        var thread = recorder.Thread;
        // The user can answer immediately. Do not let cleanup of this lease delete a resumed run's new lease.
        if (recorder.Team is not null) await recorder.Team.DisposeAsync();
        var nativeChoice = BindNativeChoice(request, pause.Question, project.Name);
        // The approval must keep its exact pending action. A masked picker is a presentation, not a replacement plan.
        var question = nativeChoice is null || nativeChoice.IsApproval ? pause.Question
            : pause.Question with { Question = nativeChoice.Question, Options = nativeChoice.Options };
        var text = question.ToText() + FinalReport.BusinessMemory(recorder.Investigation);
        if (nativeChoice is null) await progress.FinalAsync(text, cancellationToken);
        else await progress.CloseAsync();
        await recorder.UpdateThreadAsync(t =>
        {
            t.Status = ThreadStatus.AwaitingInput;
            t.PlannerModel = planning.Node.Model;
            t.PlannerSteps = planning.Steps;
            t.PlannerTokens = planning.Tokens;
            t.PlannerCachedTokens = planning.CachedTokens;
            t.ToolsNodeTokens = planning.ToolsNodeTokens;
            t.InvestigationJson = recorder.Investigation.ToJson();
            t.BenchmarkJson = ThreadBenchmark.Current?.Save(null);
            t.PlanningMs = (t.PlanningMs ?? 0) + planClock.ElapsedMilliseconds;
            AddPlanningTimes(t, planning);
            t.FinalResponse = text;
            t.TotalMs = (t.TotalMs ?? 0) + total.ElapsedMilliseconds;
        });
        // A dashboard thread has no session: its permission requests are answered on the thread page, under its own key.
        questions.Add(thread.Id, project.ProjectId, request.SessionId ?? PendingQuestionStore.ThreadSession(thread.Id), question,
            pause.Conversation with
            {
                UnitTests = unitTests, Lessons = recorder.Lessons, InteractiveWorkspace = request.InteractiveWorkspace,
                Session = request.Session
            }, nativeChoice);
        if (question.Approval is not null)
            eventBus.Publish(AppEvent.Create(AppEventTypes.ApprovalRequested, new { ThreadId = thread.Id, project.ProjectId }, thread.Id));
        var shown = Truncate(question.Question.ReplaceLineEndings(" "), 200);
        recorder.Log(ActivityLevel.Info, Lang.T($"Planner bertanya ke developer; thread menunggu jawaban: {shown}", $"The planner asked the developer; the thread waits for the answer: {shown}"));
        return new ThreadResult(thread.Id, ThreadStatus.AwaitingInput, progress.Transcript, TotalTokens(thread)) { NativeChoice = nativeChoice };
    }
}
