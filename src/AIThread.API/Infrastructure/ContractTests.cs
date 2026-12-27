using System.Data.Common;
using System.Text.RegularExpressions;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Memory;
using AIThread.Service.Models;
using AIThread.Service.Security;
using AIThread.Service.UnitTests;
using AIThread.Service.Verification;
using Microsoft.EntityFrameworkCore;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIThread.API.Infrastructure;

internal static class ContractTests
{
    // A passing summary, a matching filename or another method in the same test class is not execution evidence.
    internal static async Task<(Dictionary<int, ContractImpact.Proof> Proofs, bool Partial)> FindAsync(
        LongMemoryStore store, ImpactProject project, SecretPolicy policy, HashSet<string> boundaries,
        ContractDiff.Result diff, ContractCode.References references, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(project.Key) || store.HasReplica && !store.RemoteConnected) return ([], true);
        var binding = store.BindingId;
        const int maxTests = 500;
        var proofs = new Dictionary<int, ContractImpact.Proof>();
        var partial = false;
        var remaining = 12 * 1024 * 1024;
        try
        {
            await using var db = await store.CreateUnitTestsAsync(ct);
            var tests = await db.UnitTestCases.AsNoTracking().Where(t => t.ProjectKey == project.Key && t.State == UnitTestState.Active
                    && t.LastResult == UnitTestResult.Passed && t.LastRunAt != null && t.LastInputHash != null)
                .OrderByDescending(t => t.LastRunAt).ThenBy(t => t.Number)
                .Select(t => new UnitTestCase { Id = t.Id, Number = t.Number, ProjectKey = t.ProjectKey, TestFile = t.TestFile,
                    Framework = t.Framework, TestProject = t.TestProject, Selector = t.Selector, TargetFiles = t.TargetFiles,
                    LastRunAt = t.LastRunAt, LastInputHash = t.LastInputHash })
                .Take(maxTests + 1).ToListAsync(ct);
            if (tests.Count == 0) return ([], binding != store.BindingId);
            partial = tests.Count > maxTests;
            var ids = tests.Take(maxTests).Select(t => t.Id).ToArray();
            var runs = await db.UnitTestRuns.AsNoTracking().Where(r => r.ProjectKey == project.Key && ids.Contains(r.UnitTestCaseId))
                .Select(r => new { r.UnitTestCaseId, r.ProjectKey, r.CreatedAt, r.Result, r.Phase })
                .ToListAsync(ct);
            var latest = runs.Where(r => r.ProjectKey == project.Key && r.Phase != UnitTestRun.Baseline)
                .GroupBy(r => r.UnitTestCaseId).ToDictionary(g => g.Key,
                    g => g.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Result == UnitTestResult.Passed).First());
            foreach (var group in tests.Take(maxTests).Where(t => latest.ContainsKey(t.Id)).GroupBy(t => t.TestFile))
            {
                ct.ThrowIfCancellationRequested();
                var file = group.Key;
                if (remaining <= 0) { partial = true; break; }
                if (!Input(file)) continue;
                var source = SecretRules.Redact(await File.ReadAllTextAsync(Path.Combine(project.Root, file), ct), false, policy.Keys, (_, _) => "_");
                var first = group.First();
                var directory = project.Root;
                if (first.Framework == TestSuite.Pytest && first.TestProject is { Length: > 0 } manifest
                    && !Path.IsPathRooted(manifest) && !manifest.Contains("..") && !manifest.Contains(':'))
                    directory = Path.Combine(project.Root, Path.GetDirectoryName(manifest) ?? "");
                var suite = new TestSuite(first.Framework, "", first.TestProject ?? "", directory, project.Root, TestReportFormat.ExitCode);
                // Two tests with the same selector cannot establish which body produced a result.
                var methods = TestDiscovery.InContent(file, source, suite).GroupBy(m => m.Selector, StringComparer.Ordinal)
                    .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
                var csharp = file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    ? CSharpSyntaxTree.ParseText(source, cancellationToken: ct).GetRoot(ct).DescendantNodes().OfType<MethodDeclarationSyntax>().ToLookup(m => m.Identifier.ValueText)
                    : null;
                foreach (var test in group)
                {
                    ct.ThrowIfCancellationRequested();
                    if (test.ProjectKey != project.Key || test.LastRunAt is not DateTime time || time > DateTime.UtcNow
                        || !latest.TryGetValue(test.Id, out var run) || run.Result != UnitTestResult.Passed
                        || run.Phase is not (UnitTestRun.After or UnitTestRun.Manual) || run.CreatedAt < time || run.CreatedAt > time.AddMinutes(5)
                        || run.CreatedAt > DateTime.UtcNow
                        || !methods.TryGetValue(test.Selector, out var method)) continue;
                    var start = method.StartLine;
                    string body;
                    if (csharp != null)
                    {
                        var matches = csharp[method.MethodName].Where(m => m.GetLocation().GetLineSpan().EndLinePosition.Line + 1 == method.EndLine).Take(2).ToArray();
                        if (matches.Length != 1) continue;
                        var block = (Microsoft.CodeAnalysis.SyntaxNode?)matches[0].Body ?? matches[0].ExpressionBody;
                        if (block == null) continue;
                        start = block.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        body = block.ToString();
                    }
                    else
                    {
                        body = TestDiscovery.Slice(source, start, method.EndLine);
                        if (TestSuite.IsNode(test.Framework) && Regex.Matches(body, @"\b(?:it|test)\s*\(", RegexOptions.CultureInvariant,
                                TimeSpan.FromMilliseconds(100)).Count != 1) continue;
                    }
                    var hits = references.Find(file, body).Where(h => diff.Changes[h.Change].Since is DateTime since && time >= since).ToArray();
                    if (hits.Length == 0 || !UnitTestText.Lines(test.TargetFiles).All(Input) || UnitTestText.InputHash(project.Root, test) != test.LastInputHash) continue;
                    foreach (var hit in hits)
                    {
                        if (proofs.TryGetValue(hit.Change, out var current) && current.RunAt >= time) continue;
                        proofs[hit.Change] = new(test.DisplayNumber, time, file, start + hit.Line - 1);
                    }
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is DbException or UnauthorizedAccessException or IOException or RegexMatchTimeoutException or RegexParseException || StoreErrors.IsUnreachable(ex)))
        { partial = true; }
        return binding == store.BindingId ? (proofs, partial) : ([], true);

        bool Input(string relative)
        {
            if (!RepoSources.Allowed(project.Root, relative, policy, boundaries, tests: true)) return false;
            var info = new FileInfo(Path.Combine(project.Root, relative));
            if (!info.Exists) return false;
            if (info.Length > RepoSources.MaxBytes || (remaining -= (int)info.Length) < 0) { partial = true; return false; }
            return true;
        }
    }
}
