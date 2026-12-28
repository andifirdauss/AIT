using System.Globalization;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    public async Task<ThreadResult?> RunNativeAnswerAsync(ThreadRequest request, NativeChoiceClient client, string toolUseId,
        NativeChoiceAnswer answer, IThreadObserver observer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Source != ThreadSource.ClaudeCode || string.IsNullOrWhiteSpace(request.SessionId) ||
            questions.TryTakeNative(request.SessionId, request.ProjectId, client, toolUseId, answer) is not { } pending)
            return null;

        using var language = Lang.Use(pending.NativeChoice!.Language);
        PreparedThread? prepared = null;
        try
        {
            var reply = Redacted(request with
            {
                Prompt = answer.Option?.ToString(CultureInfo.InvariantCulture) ?? answer.Text!.Trim(),
                NativeChoiceClient = request.NativeChoiceClient == client ? client : null
            });
            var plannerAnswer = answer.Option is not null
                ? pending.Question.AnswerFor(reply.Prompt)
                : PlannerQuestion.FreeTextAnswer(reply.Prompt);
            if (await ResumeAsync(pending, reply.Prompt, cancellationToken, reply) is { } resumed)
                prepared = resumed with { PlannerAnswer = plannerAnswer };
        }
        finally
        {
            // The binding was consumed, so a failed preparation must not leave the thread waiting without a question.
            if (prepared is null)
                await UnansweredQuestions.CloseAsync(dbFactory, eventBus, [pending.ThreadId],
                    Lang.T("Pertanyaan AIT tidak dapat dilanjutkan.", "The AIT question could not be resumed."));
        }

        return prepared is null ? null : await ExecuteAsync(prepared, observer, cancellationToken);
    }
}
