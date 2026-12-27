using System.Text.Json;
using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class LearningPolicyStore
{
    private static LearningPolicy ReadPolicy(string json)
    {
        var policy = JsonSerializer.Deserialize<LearningPolicy>(json) ?? throw new JsonException();
        Validate(policy);
        return policy;
    }
}
