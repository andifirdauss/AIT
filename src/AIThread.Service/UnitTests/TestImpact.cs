using System.Text.RegularExpressions;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Service.Memory;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.UnitTests;

// File-level evidence only. Scans are incremental, not an exhaustive dependency index. Use positive edges to
// promote checks, never to remove a check selected by the project, the plan, a previous round or the baseline.
internal sealed class TestImpact
{
    private const int Nearby = 0, Caller = 1, Endpoint = 2, Wider = 3;
    private const int MaxPaths = 256, MaxEdges = 512, MaxHops = 3;
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private readonly HashSet<string> _files;
    private readonly Dictionary<string, int> _paths = new(IgnoreCase);
    private readonly Dictionary<string, int> _symbols = new(IgnoreCase);
    private readonly List<string> _roots = [];
    private readonly bool _contractPath;
    private bool _partial;

    internal TestImpact(IReadOnlyCollection<string> files)
    {
        _files = files.Select(UnitTestSelection.Normalize).Where(f => f.Length > 0).ToHashSet(IgnoreCase);
        foreach (var path in _files)
        {
            _paths[path] = Nearby;
            var layer = CodeMapHeuristics.Layer(path);
            if (layer == MemoryLayer.Test) continue;
            if (layer is MemoryLayer.Entry or MemoryLayer.Infra || ContractPath.IsMatch(path)) _contractPath = true;
            _roots.Add(path);
        }
        _partial = _roots.Count > 0;
    }

    internal bool Matches(IReadOnlyCollection<string> files) => _files.SetEquals(files.Select(UnitTestSelection.Normalize));
    internal bool NeedsGraph => _roots.Count is > 0 and <= MaxPaths;

    // Follow resolved callers, including consumers of an HTTP endpoint. Bound the query per level, not per file.
    // No model calls, requests to the endpoints or source reads. A failed/limited walk stays partial.
    internal async Task TraceAsync(AIThreadDbContext db, Guid projectId, CancellationToken token)
    {
        var scans = db.CodeFunctionScans.AsNoTracking().Where(s => s.ProjectId == projectId);
        var roots = await scans.Where(s => _roots.Contains(s.Path) && s.Status == FunctionScanStatus.Done)
            .OrderBy(s => s.Path).ThenBy(s => s.Symbol).Select(s => new { s.Path, s.Symbol }).Take(MaxEdges + 1).ToListAsync(token);
        foreach (var root in roots) Promote(_symbols, root.Symbol, Nearby);
        var frontier = _roots;
        var incomplete = roots.Count > MaxEdges || roots.DistinctBy(s => s.Path, IgnoreCase).Count() != _roots.Count;
        for (var hop = 0; hop < MaxHops && frontier.Count > 0; hop++)
        {
            var rows = await db.CodeFunctionCalls.AsNoTracking()
                .Where(c => c.CodeFunctionScan!.ProjectId == projectId && c.CodeFunctionScan.Status == FunctionScanStatus.Done
                    && c.ResolvedPath != null && frontier.Contains(c.ResolvedPath))
                .OrderBy(c => c.CodeFunctionScan!.Path).ThenBy(c => c.Line).ThenBy(c => c.Id)
                .Select(c => new { Path = c.CodeFunctionScan!.Path, c.CodeFunctionScan.Symbol, c.ResolvedPath, c.ResolvedSymbol, c.Kind })
                .Take(MaxEdges + 1).ToListAsync(token);
            var reached = new HashSet<string>(IgnoreCase);
            var next = new List<string>();
            foreach (var edge in rows.Take(MaxEdges))
            {
                var path = UnitTestSelection.Normalize(edge.Path);
                var target = UnitTestSelection.Normalize(edge.ResolvedPath!);
                if (path.Length == 0 || !_paths.TryGetValue(target, out var targetRank)) { incomplete = true; continue; }
                if (!string.IsNullOrEmpty(edge.ResolvedSymbol)) Promote(_symbols, edge.ResolvedSymbol, targetRank);
                else incomplete = true;
                var layer = CodeMapHeuristics.Layer(path);
                var rank = layer == MemoryLayer.Entry || targetRank == Endpoint || edge.Kind == CodeCallKind.Http ? Endpoint : Caller;
                if (layer is MemoryLayer.Entry or MemoryLayer.Test || edge.Kind == CodeCallKind.Http) reached.Add(target);
                if (_paths.TryAdd(path, rank))
                {
                    if (layer != MemoryLayer.Test) next.Add(path);
                    reached.Add(target);
                }
                else Promote(_paths, path, rank);
                Promote(_symbols, edge.Symbol, _paths[path]);
            }
            if (rows.Count > MaxEdges || next.Count > MaxPaths) return;
            if (frontier.Any(p => !reached.Contains(p) && _paths[p] != Endpoint)) incomplete = true;
            frontier = next;
        }
        if (incomplete || frontier.Count != 0) return;

        // A caller chain alone cannot rule out a missing branch. Do not narrow on unscanned roots, a failed
        // scan, or unresolved local calls. In particular, do not equate a missing reverse edge with no callers.
        _partial = await scans.AnyAsync(s => s.Status != FunctionScanStatus.Done || s.Calls.Any(c => c.ResolvedPath == null
            && (c.Kind == CodeCallKind.Method || c.Kind == CodeCallKind.Function || c.Kind == CodeCallKind.Http)), token);
    }

    private static void Promote(Dictionary<string, int> map, string key, int rank)
    {
        if (key.Length > 0 && map.GetValueOrDefault(key, Wider) > rank) map[key] = rank;
    }

    internal Selection Select(UnitTestSession session, ThreadPlan? plan, IReadOnlyCollection<string> modules, IReadOnlyList<TaskResult> changes)
    {
        var priority = new Dictionary<Guid, int>();
        if (session.Settings.Mode == UnitTestMode.Off) return new([], priority, null);
        var decisions = plan?.Tests?.Decisions ?? [];
        var retired = decisions.Where(d => d.Decision == PlanTests.Obsolete).Select(d => d.Test).ToHashSet(IgnoreCase);
        var updated = decisions.Where(d => d.Decision == PlanTests.Update).Select(d => d.Test).ToHashSet(IgnoreCase);
        var moduleSet = modules.Where(m => !string.IsNullOrWhiteSpace(m)).ToHashSet(IgnoreCase);
        var active = new List<UnitTestCase>();
        foreach (var test in session.Present)
        {
            if (test.State != UnitTestState.Active || test.ProjectKey != session.Project.Key) continue;
            if (retired.Count > 0 && retired.Contains(test.DisplayNumber))
            {
                session.Relevant.Remove(test.Id);
                continue;
            }
            var rank = updated.Count > 0 && updated.Contains(test.DisplayNumber) ? Nearby : Rank(test);
            if (!priority.TryAdd(test.Id, rank)) continue;
            active.Add(test);
            if (rank < Wider || test.Module is not null && moduleSet.Contains(test.Module)) session.Relevant.Add(test.Id);
        }

        // No relation at all is not a successful verification. Do not turn a random green suite into evidence.
        var contract = plan is not null && (_contractPath || plan.Contract.Count > 0 || changes.Any(ContractChanged));
        var uncertain = _partial || changes.Any(c => c.Status == ThreadTaskStatus.Succeeded && string.IsNullOrEmpty(c.Diff));
        var expand = session.Settings.Mode == UnitTestMode.All || contract || plan is not null && uncertain && session.Relevant.Count > 0;
        if (expand) session.Relevant.UnionWith(priority.Keys);
        else active.RemoveAll(t => !session.Relevant.Contains(t.Id));
        foreach (var test in session.NewTests)
            if (priority.TryAdd(test.Id, Nearby)) active.Add(test);
        var reason = session.Settings.Mode == UnitTestMode.All ? Lang.T("mode semua", "all mode")
            : contract ? Lang.T("kontrak atau konfigurasi", "contract or configuration")
            : expand ? Lang.T("data dampak belum lengkap", "incomplete impact data") : null;
        return new(active.OrderBy(t => priority[t.Id]).ToList(), priority, reason);
    }

    private int Rank(UnitTestCase test)
    {
        var rank = _paths.GetValueOrDefault(UnitTestSelection.Normalize(test.TestFile), Wider);
        if (rank == Nearby) return rank;
        foreach (var file in UnitTestText.Lines(test.TargetFiles))
            rank = Math.Min(rank, _paths.GetValueOrDefault(UnitTestSelection.Normalize(file), Wider));
        if (rank != Nearby && _symbols.Count > 0)
            foreach (var symbol in UnitTestText.Lines(test.TargetSymbols))
                rank = Math.Min(rank, _symbols.GetValueOrDefault(symbol, Wider));
        return rank;
    }

    private static readonly Regex ContractPath = new(@"(?:^|/)(?:interfaces?|contracts?|dtos?|schemas?|migrations?)/|(?:dto|contract|request|response|schema|openapi|swagger|event|message)\.|\.(?:proto|graphql|gql|wsdl|xsd|sql)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Surface = new(@"\b(?:public|protected|export|interface|record|enum|struct|pub|Map(?:Get|Put|Post|Delete|Patch)|Route|Http(?:Get|Put|Post|Delete|Patch))\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // Compare declarations, not bodies: changing the result of a one-line public method need not change its API.
    internal static bool ContractChanged(TaskResult change)
    {
        if (change.Status != ThreadTaskStatus.Succeeded || CodeMapHeuristics.Layer(change.File) == MemoryLayer.Test) return false;
        if (string.IsNullOrEmpty(change.Diff)) return false;
        if (change.Diff.Contains("more diff lines)", StringComparison.Ordinal)) return true;
        var signatures = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in change.Diff.AsSpan().EnumerateLines())
        {
            if (line.Length < 2 || line[0] is not ('+' or '-') || line.StartsWith("+++") || line.StartsWith("---")) continue;
            var text = line[1..].Trim();
            if (!Surface.IsMatch(text)) continue;
            var body = text.IndexOf("=>", StringComparison.Ordinal);
            var signature = (body < 0 ? text : text[..body].TrimEnd()).ToString();
            signatures[signature] = signatures.GetValueOrDefault(signature) + (line[0] == '+' ? 1 : -1);
        }
        return signatures.Values.Any(count => count != 0);
    }

    internal sealed record Selection(IReadOnlyList<UnitTestCase> Tests, IReadOnlyDictionary<Guid, int> Priority, string? Reason)
    {
        internal string Describe(IReadOnlyList<UnitTestCase> runnable)
        {
            Span<int> counts = stackalloc int[4];
            counts.Clear();
            foreach (var test in runnable) counts[Priority[test.Id]]++;
            return Lang.T($"Prioritas unit test: {counts[Nearby]} langsung, {counts[Caller]} pemanggil, {counts[Endpoint]} endpoint, {counts[Wider]} lainnya.",
                $"Unit test priority: {counts[Nearby]} direct, {counts[Caller]} caller, {counts[Endpoint]} endpoint, {counts[Wider]} other.")
                + (Reason is null ? string.Empty : Lang.T($" Cakupan penuh: {Reason}.", $" Full scope: {Reason}."));
        }
    }
}
