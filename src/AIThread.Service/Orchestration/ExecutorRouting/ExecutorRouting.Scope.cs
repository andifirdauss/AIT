using AIThread.Common.Entities;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    // Priority, parallelism and mode change dispatch, not the model's input. Keep the evidence when a user
    // applies a recommendation. Never store prompts, settings, keys or the router URL in benchmark JSON.
    private static string Scope(IReadOnlyList<AiNode> pool, RuntimeSettings runtime) => ThreadBenchmark.Fingerprint(new
    {
        version = 1, runtime.NineRouterBaseUrl, runtime.SkillPromptMaxChars, runtime.ExecutorMaxRetries, runtime.BuildEnabled,
        executors = pool.OrderBy(n => n.Id).Select(n => new
        {
            n.Id, n.Model, n.Temperature, n.MaxTokens, n.SystemPrompt, n.FallbackNodeId,
            skills = n.Skills.OrderBy(s => s.Order).Select(s => new { s.SkillId, hash = s.Skill?.ContentHash })
        })
    });
}
