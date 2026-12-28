using System.Data.Common;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Discovery;

public sealed partial class IntegrationAdvisor
{
    private async Task<List<string[]>> MemoryCluesAsync(DiscoveryInput input, string? hint, IReadOnlyDictionary<string, string> names, CancellationToken ct)
    {
        var clues = new List<string[]>();
        if (hint is null || !input.AllowMemory || string.IsNullOrWhiteSpace(input.SourceKey)) return clues;
        try
        {
            var query = new MemoryQuery(MemoryLevel.Long, MemoryType.Project, input.SourceId, hint, PageSize: 8) { ActiveOnly = true };
            var page = await memory.QueryAsync(query, ct);
            foreach (var item in page.Items)
            {
                if (item.ProjectId != input.SourceId || item.ProjectKey != input.SourceKey || item.Type != MemoryType.Project ||
                    item.Level != MemoryLevel.Long || item.ReviewReason != null || item.GitState is GitChangeState.Discarded or
                    GitChangeState.Lost or GitChangeState.OnOtherBranch or GitChangeState.Stashed) continue;
                var words = DiscoveryClues.Extract(item.Description, names, secrets);
                if (words.Length == 0 || !words.Contains(hint) && !string.Equals(item.Module, hint, StringComparison.OrdinalIgnoreCase)) continue;
                clues.Add(words);
                if (clues.Count == 3) break;
            }
        }
        catch (Exception error) when (error is DbException or IOException or TimeoutException or InvalidOperationException or NotSupportedException)
        {
            // Memory is supplemental. A disconnected store does not prevent analysis of the scanner evidence.
        }
        return clues;
    }
}
