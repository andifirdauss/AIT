namespace AIThread.Service.Orchestration;

public sealed partial class PendingQuestionStore
{
    public string? BeginAllConfirmation(PendingQuestion pending)
    {
        if (pending.Question.Approval?.Request.AllowAll != true) return null;
        var challenge = Guid.NewGuid().ToString("N");
        return Replace(pending, pending with { AllConfirmation = challenge }) ? challenge : null;
    }
}
