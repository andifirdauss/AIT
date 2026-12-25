using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Memory;

namespace AIThread.Service.Orchestration;

public sealed partial class MemoryExtractor
{
    private static ChangeLogEntry QualifyEntry(ChangeLogEntry entry, ChangeEvidence evidence, ExecutionSummary? execution, string language)
    {
        using var scope = Lang.Use(language);
        var status = evidence.Qualification();
        if (!evidence.Partial && !evidence.Failed && !evidence.RolledBack)
            return entry with { Notes = [.. entry.Notes, status] };

        // A confident wrapper or extractor cannot turn an unfinished plan into a feature, rule or flow.
        // Retain the actual edits and identify the remaining work independently of the model's narrative.
        var unfinished = (execution?.Results ?? [])
            .Where(r => r.Status != ThreadTaskStatus.Succeeded && !FinalReport.IsFixTask(r.TaskKey))
            .Select(r => $"`{r.File}` ({r.TaskKey})");
        var title = entry.Files.Count > 0 ? $"{status} `{entry.Files[0].Path}`" : status;
        return new ChangeLogEntry(title, evidence.Partial ? Lang.T("Belum selesai: ", "Unfinished: ") + string.Join(", ", unfinished) : null,
            entry.Files.Select(f => f with { Note = null }).ToList(), [], [], []);
    }
}
