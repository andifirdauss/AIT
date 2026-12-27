using System.Text.Json;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeReviewer
{
    private static HashSet<Guid> Verified(string content, Dictionary<Guid, string> citations)
    {
        var verdicts = JsonSerializer.Deserialize<Verdict[]>(content, Json);
        if (verdicts is null || verdicts.Length != citations.Count) return [];
        var verified = new HashSet<Guid>();
        foreach (var verdict in verdicts)
        {
            // Reject the entire response on unknown, duplicate, incomplete or inconsistent verdicts.
            if (verdict is null || !citations.Remove(verdict.Id, out var expected)
                || verdict.Citation != (verdict.Verified ? expected : string.Empty)) return [];
            if (verdict.Verified) verified.Add(verdict.Id);
        }
        return verified;
    }
}
