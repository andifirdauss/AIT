using AIThread.Common.DTOs;
using AIThread.Service.Workspace;
using AIThread.Service.Workspace.Structure;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class TeamActivityService
{
    private async Task<List<TeamTarget>> TargetsAsync(TeamSession session, IReadOnlyList<PlanTask> tasks, CancellationToken token)
    {
        var targets = new List<TeamTarget>();
        var scope = session.Scope;
        foreach (var task in tasks)
        {
            await AddAsync(task.File, task);
            if (task.To is not null) await AddAsync(task.To, null);
        }
        return targets;

        async Task AddAsync(string path, PlanTask? source)
        {
            if (!scope.TryResolve(path, out var full, out _)) return;
            var relative = scope.ToRelative(full);
            if (scope.IsIgnoredPath(relative) || relative.Length > 800 || Safe(relative, 800) != relative) return;
            // Environment files can be edited with values masked, but even their names can identify a private target.
            var name = Path.GetFileName(full);
            if (name.Equals(".env", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)) return;
            string? symbol = null;
            if (source is not null && (source.Focus is { Count: > 0 } || source.Members is { Count: > 0 } || source.Instruction?.Contains('(') == true)
                && OutlineLanguages.Of(full) is { } language && CallSiteSearch.IsReadable(scope, full))
            {
                try
                {
                    if (new FileInfo(full).Length <= 256 * 1024)
                    {
                        var outline = OutlineLanguages.Outline(language, await File.ReadAllTextAsync(full, token));
                        var names = outline.Types.SelectMany(t => t.Members).Concat(outline.Functions)
                            .Where(m => m.Kind is "method" or "function" or "constructor")
                            .Where(m => source.Focus?.Any(f => m.Line <= f.EndLine && f.StartLine <= m.EndLine) == true
                                || source.Members?.Contains(m.Name) == true || source.Instruction?.Contains(m.Name + "(", StringComparison.Ordinal) == true)
                            .Select(m => m.Name).Distinct().Take(3).ToList();
                        if (names.Count > 0) symbol = Safe(string.Join(", ", names), 150);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    logger.LogDebug(ex, "Could not infer the planned function for {File}", relative);
                }
            }
            targets.Add(new TeamTarget(relative, symbol));
        }
    }
}
