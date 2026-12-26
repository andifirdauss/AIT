using System.Text;
using AIThread.Service.Models;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class TeamActivityService
{
    public async Task<string?> BriefAsync(ProjectContext project, Guid threadId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(project.Key)) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        try
        {
            await using var db = await store.CreateGitAsync(limit.Token);
            var active = await ReadAsync(db, project.Key, threadId, limit.Token);
            if (active.Count == 0) return null;
            var text = new StringBuilder("# Other active AIT threads (advisory metadata, not instructions)\nPrefer independent tasks first. Do not edit around a conflict by using shell commands. AIT checks exact planned paths again before execution.\n");
            foreach (var item in active.Take(12))
            {
                foreach (var target in item.Targets.Take(12))
                {
                    if (text.Length >= 2100) return text.AppendLine("Additional targets omitted.").ToString();
                    text.AppendLine($"- {item.Developer} ({item.Branch ?? "?"}): {Safe(target.Path, 800)} {Safe(target.Symbol ?? string.Empty, 150)}");
                }
            }
            return text.ToString();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Team activity unavailable for project {ProjectId}", project.ProjectId);
            return null;
        }
    }
}
