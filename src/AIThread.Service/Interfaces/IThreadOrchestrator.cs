using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Models;
using AIThread.Service.Testing;

namespace AIThread.Service.Interfaces;

public interface IThreadOrchestrator
{
    // Runs planner -> parallel executors -> wrapper. Failures are reported in the result, not thrown.
    Task<ThreadResult> RunAsync(ThreadRequest request, IThreadObserver observer, CancellationToken cancellationToken);

    // Resumes only the planner question bound to this native tool call. Returns null if it cannot be resumed.
    Task<ThreadResult?> RunNativeAnswerAsync(ThreadRequest request, NativeChoiceClient client, string toolUseId,
        NativeChoiceAnswer answer, IThreadObserver observer, CancellationToken cancellationToken);

    // Fire-and-forget variant for runs started from the dashboard. Returns the thread id once it exists.
    Task<Guid> StartInBackgroundAsync(ThreadRequest request, CancellationToken cancellationToken);

    // Runs the planned tasks of a finished thread that did not succeed again, from its stored plan (no planner call),
    // then verifies and wraps again. Throws AppValidationException when the thread cannot be retried.
    Task<ThreadResult> RetryAsync(Guid threadId, IThreadObserver observer, CancellationToken cancellationToken);

    // Validates like RetryAsync, then runs in the background. Returns the thread id.
    Task<Guid> RetryInBackgroundAsync(Guid threadId, CancellationToken cancellationToken);

    // Runs the Auto Testing of a completed thread again in the background (e.g. after the app was started), from its
    // stored test plan, with login when given (not stored). Throws AppValidationException when the thread has nothing
    // to test. Returns the thread id.
    Task<Guid> RetestInBackgroundAsync(Guid threadId, TestLogin? login, CancellationToken cancellationToken);

    // Runs one of the tester's suggested follow-up tests of a completed thread in the background. Throws
    // AppValidationException when the thread or the suggestion cannot run. Returns the thread id.
    Task<Guid> FollowUpInBackgroundAsync(Guid threadId, int number, CancellationToken cancellationToken);

    // Runs a project's test scenario in the background on the thread it came from. acknowledge: the developer accepts
    // that it creates real data (asked once per project). Throws AppValidationException with what is missing. Returns
    // that thread's id.
    Task<Guid> ScenarioInBackgroundAsync(Guid projectId, Guid scenarioId, bool acknowledge, CancellationToken cancellationToken);

    // The thread page's answer to a permission request (a paused planner, or a commit/push of a finished thread).
    // Throws AppValidationException when the thread waits for none. Returns the thread id.
    Task<Guid> ApproveInBackgroundAsync(Guid threadId, ApprovalDecision decision, CancellationToken cancellationToken);

    // Answers exactly one pending question or permission; never falls back to a new chat turn.
    Task<Guid> ReplyInBackgroundAsync(Guid threadId, ThreadInteractionReply reply, CancellationToken cancellationToken);
}
