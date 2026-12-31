using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerAgent
{
    private PlannerToolOutcome AskUser(JsonObject args, PlannerInput input, PlannerRun run, ThreadRecorder recorder, CancellationToken cancellationToken)
    {
        const string blocked = "Do not guess or infer permission. Call submit_plan without dependent tasks and explain the unresolved question.";
        if (!input.CanAsk)
            return new PlannerToolOutcome("Error: the developer cannot be asked here. " + blocked, null, true);
        if (!run.Unlimited && run.Step >= run.MaxSteps)
            return new PlannerToolOutcome("Error: no steps left for a question. " + blocked, null, true);
        if (run.QuestionsAsked >= MaxQuestions)
            return new PlannerToolOutcome($"Error: you already asked {run.QuestionsAsked} questions. " + blocked, null, true);

        var question = PlannerToolRunner.Str(args, "question");
        if (question is null) return new PlannerToolOutcome("Error: \"question\" is required.", null, true);

        PlannerQuestion pending;
        if (TechnicalChoices.TryResolve(args, input, recorder.Thread.Id, recorder.Investigation, run.Messages, secrets, cancellationToken) is { } choice)
        {
            if (choice.Activity is not null) recorder.Log(ActivityLevel.Info, choice.Activity);
            if (choice.Outcome.Question is null) return choice.Outcome;
            pending = choice.Outcome.Question;
        }
        else pending = new PlannerQuestion(question, (args["options"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(o => (Label: PlannerToolRunner.Str(o, "label"), Description: PlannerToolRunner.Str(o, "description")))
            .Where(o => o.Label is not null)
            .Take(4)
            .Select(o => new QuestionOption(o.Label!, o.Description))
            .ToList());
        // Committed tasks already ran: the developer answers knowing that.
        if (input.Stream is { Executed: > 0 } stream)
        {
            var note = Lang.T($"\n\n_Catatan AIT: {stream.Executed} tugas yang sudah di-commit planner sudah dijalankan dan tetap ada; planner bisa menambah tugas untuk menyesuaikannya._",
                $"\n\n_AIT note: {stream.Executed} task(s) the planner committed have already run and stay; the planner can add tasks to adjust them._");
            pending = pending with { Question = pending.Question + note };
        }
        return new PlannerToolOutcome(string.Empty, null, Question: pending);
    }
}
