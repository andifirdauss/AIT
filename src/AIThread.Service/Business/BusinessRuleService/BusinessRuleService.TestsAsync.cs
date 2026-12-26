using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.UnitTests;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Business;

public sealed partial class BusinessRuleService
{
    private async Task<(List<BusinessRuleTestDto> Tests, List<BusinessRuleTestDto> Candidates)> TestsAsync(string key,
        string module, BusinessRules.Rule rule, List<BusinessRuleLinkDto> links, CancellationToken cancellationToken)
    {
        if (rule.Duplicate) return ([], []);
        var linked = BusinessRules.Tests(rule.Text).ToHashSet();
        var files = links.Where(l => l.Kind == "file" || l.Path is not null).Select(l => l.Path ?? l.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var symbols = links.Where(l => l.Kind == "function").Select(l => l.Value).ToHashSet();
        var tests = new List<BusinessRuleTestDto>();
        var candidates = new List<(int Score, BusinessRuleTestDto Test)>(10);
        await using var db = await longStore.CreateUnitTestsAsync(cancellationToken);
        var query = db.UnitTestCases.AsNoTracking().Where(t => t.ProjectKey == key && t.State == UnitTestState.Active)
            .OrderBy(t => t.Number).Select(t => new { t.Id, t.Number, t.Title, t.TestFile, t.MethodName, t.LastResult,
                t.Module, t.Purpose, t.TargetFiles, t.TargetSymbols });
        await foreach (var test in query.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            var number = UnitTestCase.FormatNumber(test.Number);
            var direct = linked.Contains(number);
            var score = 0;
            if (!direct)
            {
                if (BusinessRules.Ids(test.Title).Contains(rule.Id, StringComparer.OrdinalIgnoreCase) ||
                    test.Purpose is { } purpose && BusinessRules.Ids(purpose).Contains(rule.Id, StringComparer.OrdinalIgnoreCase)) score += 8;
                if (symbols.Count != 0 && UnitTestText.Lines(test.TargetSymbols).Any(symbols.Contains)) score += 4;
                if (files.Count != 0 && UnitTestText.Lines(test.TargetFiles?.Replace('\\', '/')).Any(files.Contains)) score += 2;
                if (string.Equals(module, test.Module, StringComparison.OrdinalIgnoreCase)) score++;
                if (score == 0 || candidates.Count == 10 && score <= candidates[^1].Score) continue;
            }
            var dto = new BusinessRuleTestDto(test.Id, number, test.Title, test.TestFile, test.MethodName, test.LastResult);
            if (direct) tests.Add(dto);
            else
            {
                if (candidates.Count == 10) candidates.RemoveAt(9);
                var index = candidates.FindIndex(t => t.Score < score);
                candidates.Insert(index < 0 ? candidates.Count : index, (score, dto));
            }
        }
        return (tests, candidates.Select(t => t.Test).ToList());
    }
}
