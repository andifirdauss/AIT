using AIThread.Common.Entities;
using AIThread.Service.Verification;

namespace AIThread.Service.UnitTests;

public sealed partial class UnitTestExecutor
{
    // Splitting a suite is safe only when the runner can express the entire selection without falling back to
    // an unfiltered run. Otherwise move the whole command to its earliest tier rather than running it twice.
    private static IEnumerable<(TestSuite Suite, List<UnitTestCase> Tests)> Prioritize(
        List<(TestSuite Suite, List<UnitTestCase> Tests)> groups, IReadOnlyDictionary<Guid, int> priority)
    {
        var batches = new List<(TestSuite Suite, List<UnitTestCase> Tests)>(groups.Count);
        int Rank(UnitTestCase test) => priority.GetValueOrDefault(test.Id, int.MaxValue);
        foreach (var (suite, tests) in groups)
        {
            var first = Rank(tests[0]);
            if (tests.Any(t => Rank(t) != first) && TestCommandResolver.CanPartition(suite, tests))
            {
                foreach (var tier in tests.GroupBy(Rank)) batches.Add((suite, tier.ToList()));
            }
            else batches.Add((suite, tests));
        }
        return batches.OrderBy(batch => batch.Tests.Min(Rank));
    }
}
