using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    // Kutipan hanya hidup selama panggilan ini. Klaim bebas dan confidence model bukan izin publikasi.
    private async Task VerifyBatchAsync(RepoProject project, LearningPolicy learning, List<Observation> observations,
        int first, Evidence[] batch, LearningBudget? budget, CancellationToken ct)
    {
        var items = new Dictionary<Guid, KnowledgeReviewItem>();
        var reasons = new Dictionary<Guid, string>();
        for (var i = first; i < observations.Count; i++)
        foreach (var f in observations[i].Findings)
        {
            if (reasons.ContainsKey(f.Id)) continue;
            var file = batch.FirstOrDefault(b => b.File.Path == f.File && b.FirstLine <= f.Line && b.LastLine >= f.Line);
            if (file == null || TechnicalMemory.IsSensitive(f.File) || TechnicalMemory.IsSensitive(f.Module)
                || TechnicalMemory.IsSensitive(f.Text) || TechnicalMemory.IsSensitive(file.Text))
            {
                reasons[f.Id] = "sensitive";
                continue;
            }
            reasons[f.Id] = "business";
            if (!learning.UseReviewer || reviewer == null || learning.Mode == "observe") continue;
            var lines = file.Text.Replace("\r\n", "\n").Split('\n');
            int index = f.Line - file.FirstLine;
            if (string.IsNullOrWhiteSpace(lines[index]) || lines[index].Length > 400) continue;
            var from = Math.Max(0, index - 3);
            var numbered = string.Join('\n', lines.Skip(from).Take(index - from + 4)
                .Select((text, n) => $"{file.FirstLine + from + n}: {text}"));
            if (numbered.Length > 2400 || numbered.Contains("{{AIT_SECRET:", StringComparison.Ordinal)) continue;
            items.Add(f.Id, new(f.Id, f.Module, f.Text, f.File, f.Line, numbered, f.Model));
            reasons[f.Id] = "unverified";
        }
        var verified = new HashSet<Guid>();
        foreach (var group in items.Values.Chunk(5))
        {
            if (policies?.Get(project.Id) != learning) break;
            var reserved = 2_400 + group.Sum(i => i.Evidence.Length + i.Text.Length + i.File.Length + i.Module.Length + 120) / 3;
            if (budget != null && !budget.TryReserve(reserved)) break;
            var result = await reviewer!.ReviewAsync(group, 2000, ct);
            budget?.Settle(reserved, result.Tokens);
            foreach (var item in group.Where(item => result.Verified.Contains(item.Id)))
            {
                verified.Add(item.Id);
                reasons[item.Id] = "verified";
            }
        }
        for (var i = first; i < observations.Count; i++)
        {
            var observation = observations[i];
            observations[i] = observation with { Findings = observation.Findings.Select(f => f with
                { Reason = reasons[f.Id], Verified = verified.Contains(f.Id) }).ToArray() };
        }
    }
}
