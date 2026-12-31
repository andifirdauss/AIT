using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private NativeChoicePrompt? BindNativeChoice(ThreadRequest request, PlannerQuestion question, string project)
    {
        if (request.Source != ThreadSource.ClaudeCode || request.NativeChoiceClient is not { } client ||
            string.IsNullOrWhiteSpace(request.SessionId)) return null;
        if (question.Approval is { } approval)
            return request.NativeApprovals ? NativeApproval.Create(approval.Request, client, project, MaskApproval) : null;
        if (question.Options.Count is < 2 or > 4) return null;

        var prompt = question.Question.Trim();
        if (prompt.Length is 0 or > 4096) return null;
        prompt = secrets.Redact(testLogins.Redact(prompt)!);
        if (prompt.Length > 4096) return null;

        var options = new QuestionOption[question.Options.Count];
        for (var i = 0; i < options.Length; i++)
        {
            var option = question.Options[i];
            var label = option.Label.Trim();
            var description = option.Description?.Trim();
            if (label.Length is 0 or > 120 || description is { Length: > 512 }) return null;
            label = secrets.Redact(testLogins.Redact(label)!);
            description = secrets.RedactNullable(testLogins.Redact(description));
            if (label.Length > 120 || description is { Length: > 512 }) return null;
            options[i] = new QuestionOption(label, description);
        }

        return new NativeChoicePrompt($"toolu_ait_{Guid.NewGuid():N}", client, Lang.Current, prompt, options);
    }
}
