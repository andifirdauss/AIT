using AIThread.Common.DTOs;
using AIThread.Common.Enums;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    private static IReadOnlyList<MemoryModuleSummary> SummarizeModules(IReadOnlyList<MemoryIndexEntry> entries)
    {
        // A memory of several modules counts for each of them.
        return entries
            .Where(e => e.Labeled)
            .SelectMany(e => e.Modules.Select(module => (Module: module, Entry: e)))
            .GroupBy(x => (x.Module, x.Entry.Type == MemoryType.Knowledge), x => x.Entry)
            .Select(g => new MemoryModuleSummary(
                g.Key.Item1,
                g.Key.Item2,
                g.Count(),
                g.SelectMany(e => e.Layers ?? []).GroupBy(l => l).ToDictionary(x => x.Key, x => x.Count()),
                g.GroupBy(e => e.Kind!.Value).ToDictionary(x => x.Key, x => x.Count())))
            .OrderBy(s => s.Knowledge)
            .ThenByDescending(s => s.Count)
            .ThenBy(s => s.Module)
            .ToList();
    }
}
