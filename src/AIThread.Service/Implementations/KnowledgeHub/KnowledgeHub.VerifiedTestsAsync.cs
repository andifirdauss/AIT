using AIThread.Common.Enums;
using AIThread.Data.Memory;
using AIThread.Service.UnitTests;
using AIThread.Service.Workspace.Desktop;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    // A plain list of UT numbers is verifiable. Never treat arbitrary AI prose as a test result.
    private async Task<bool> VerifiedTestsAsync(Session session, string? tests, string[] files, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tests) || files.Length == 0 || longStore.HasReplica && !longStore.RemoteConnected) return false;
        var ids = new HashSet<int>();
        foreach (var label in tests.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!label.StartsWith("UT-", StringComparison.OrdinalIgnoreCase) || !int.TryParse(label.AsSpan(3), out var id) || id < 1) return false;
            ids.Add(id);
        }
        if (ids.Count > 16) return false;
        try
        {
            var p = session.Project;
            await using var db = await longStore.CreateUnitTestsAsync(ct);
            var rows = await db.UnitTestCases.AsNoTracking().Where(t => t.ProjectKey == p.ProjectKey && ids.Contains(t.Number)
                && t.State == UnitTestState.Active && t.LastResult == UnitTestResult.Passed && t.LastInputHash != null && t.LastRunAt != null)
                .Select(t => new AIThread.Common.Entities.UnitTestCase { TestFile = t.TestFile, TargetFiles = t.TargetFiles, LastInputHash = t.LastInputHash })
                .ToListAsync(ct);
            if (rows.Count != ids.Count) return false;
            foreach (var test in rows)
            {
                var paths = UnitTestText.Lines(test.TargetFiles).Append(test.TestFile).ToArray();
                if (!paths.Intersect(files, StringComparer.OrdinalIgnoreCase).Any() || paths.Any(f => !HubWatchPaths.IsSource(p.RootPath, f)
                    || !File.Exists(Path.Combine(p.RootPath, f))) || test.LastInputHash != UnitTestText.InputHash(p.RootPath, test)) return false;
            }
            return true;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && (StoreErrors.IsUnreachable(e) || e is System.Data.Common.DbException)) { return false; }
    }
}
