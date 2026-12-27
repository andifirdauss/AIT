using System.Text.Json;
using System.Text.Json.Nodes;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Memory;
using AIThread.Data.Memory;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Memory;

public sealed partial class ModuleSummaryWriter
{
    // Folds what waits for one module into its summary. Null when nothing waited or the model gave no usable state.
    private async Task<Folded?> FoldAsync(ILongMemoryDb db, Pending pending, bool withFacts, CancellationToken cancellationToken)
    {
        var (key, module) = (pending.Key, pending.Module);
        var summaries = (await db.LongMemories
                .Where(m => m.Type == MemoryType.Project && m.ProjectKey == key && m.Kind == MemoryKind.Summary && m.Module != null)
                .ToListAsync(cancellationToken))
            .Where(m => string.Equals(m.Module, module, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Id == SummaryId(key, module) ? 0 : 1)
            .ThenBy(m => m.CreatedAt)
            .ToList();
        var current = summaries.FirstOrDefault();
        var others = summaries.Skip(1).ToList();
        var watermark = summaries.Count == 0 ? NoWatermark : summaries.Max(s => s.PromotedAt);
        var replay = ReadReplay(summaries.Select(m => m.SummaryReplayJson));
        var earliest = pending.Earliest ?? watermark;

        var due = (await db.LongMemories.AsNoTracking()
                .Where(m => m.Type == MemoryType.Project && m.ProjectKey == key && m.Kind == MemoryKind.Change
                    && (m.PromotedAt > watermark || m.PromotedAt >= earliest)
                    && m.LabelVersion != null && m.ReviewReason == null)
                .ToListAsync(cancellationToken))
            .Where(m => MemoryLabels.HasModule(m.Module, m.ExtraModules, module))
            .OrderBy(m => m.PromotedAt)
            .ThenBy(m => m.Id)
            .ToList();
        var gone = await GoneThreadsAsync(due.Select(m => m.SourceThreadId), cancellationToken);
        if (gone is null) return null;
        var batch = Batch(due, gone, watermark, replay);
        var offset = batch.Previous?.Processed.Length ?? 0;
        var changes = offset == 0 && batch.Entries.Count <= MaxChangesPerCall
            ? batch.Entries : batch.Entries.Skip(offset).Take(MaxChangesPerCall).ToList();
        var processed = offset + changes.Count;
        var partialReplay = processed < batch.Entries.Count;

        // Kind is stored as text, so the facts are named one by one rather than compared as a range.
        var facts = !withFacts || partialReplay ? [] : (await db.LongMemories
                .Where(m => m.Type == MemoryType.Project && m.ProjectKey == key && (m.Kind == MemoryKind.Pitfall || m.Kind == MemoryKind.Rule
                    || m.Kind == MemoryKind.Flow || m.Kind == MemoryKind.Convention || m.Kind == MemoryKind.Architecture || m.Kind == MemoryKind.Pattern)
                    && m.LabelVersion != null && m.ReviewReason == null && m.Module != null)
                .ToListAsync(cancellationToken))
            .Where(m => string.Equals(m.Module, module, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.CreatedAt)
            .Take(MaxFactsPerCall)
            .ToList();
        // A summary a model wrote in another language (Vietnamese, say) is written again even without new entries.
        var foreign = summaries.Any(s => TextLanguage.IsForeign(s.Description));
        if (changes.Count + facts.Count + others.Count == 0 && !foreign) return null;

        var language = await LanguageAsync(db, key, changes.Concat(facts).Select(m => m.Description), current, cancellationToken);
        var input = BuildInput(module, language, batch.Previous?.Description ?? current?.Description, others, changes, facts, batch.Replaying);
        var (json, _, _) = await ai.AskJsonAsync(AgentPrompts.ModuleSummary, input, MaxTokens, cancellationToken);
        var state = ChangeLog.ParseState(json as JsonObject);
        if (ChangeLog.IsEmpty(state)) return null;
        var english = language == TextLanguage.English;
        var description = ChangeLog.Render(module, state, english);
        if (TextLanguage.IsForeign(description))
        {
            // Never stored: the facts stay, and the next pass asks again.
            logger.LogWarning("Summary of module {Module} ({Key}) came back in another language than {Language}; not saved.", module, key, language);
            return null;
        }

        // Do not expose an older state while the newer entries are still waiting. A failed model call or save
        // leaves the old summary and the last good draft intact. Resume only if the processed prefix still matches.
        if (partialReplay)
        {
            var draft = new Draft(batch.Entries.Take(processed).Select(m => m.Id).ToArray(), description);
            current!.SummaryReplayJson = JsonSerializer.Serialize(replay with { Draft = draft });
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        if (batch.Replaying) replay.Skipped.ExceptWith(batch.Entries.Select(m => m.Id));

        var sources = batch.Entries.Concat(facts).Concat(summaries).ToList();
        var layers = sources.SelectMany(m => MemoryLabels.ParseLayers(m.Layers)).Distinct().Order().ToList();
        var keywords = MemoryLabels.Keywords(MemoryAi.Strings(json?["keywords"]), module);
        if (keywords.Count == 0) keywords = MemoryLabels.Keywords(sources.SelectMany(m => MemoryLabels.SplitCsv(m.Keywords)), module);
        var name = current?.Module ?? module;

        var summary = current ?? new LongMemory
        {
            Id = SummaryId(key, module),
            Type = MemoryType.Project,
            ProjectKey = key,
            Kind = MemoryKind.Summary,
            CreatedAt = DateTime.UtcNow
        };
        summary.ProjectId ??= sources.Select(m => m.ProjectId).FirstOrDefault(id => id is not null);
        summary.ProjectName ??= sources.Select(m => m.ProjectName).FirstOrDefault(n => !string.IsNullOrEmpty(n));
        summary.Module = name;
        summary.ExtraModules = null;
        summary.Area = null;
        summary.Layers = MemoryLabels.LayersCsv(layers);
        summary.Keywords = MemoryLabels.JoinCsv(keywords);
        summary.Label = MemoryLabels.Compose(MemoryLabels.Display(null, name, layers, MemoryKind.Summary), keywords);
        summary.Description = name == module ? description : ChangeLog.Render(name, state, english);
        summary.LabelVersion = MemoryLabels.CurrentVersion;
        summary.PromotedAt = batch.Replaying || changes.Count == 0 ? watermark : changes[^1].PromotedAt;
        summary.SummaryReplayJson = replay.Skipped.Count == 0 ? null : JsonSerializer.Serialize(replay with { Draft = null });
        if (current is null) db.LongMemories.Add(summary);
        foreach (var other in others) db.LongMemories.Remove(other);
        // The facts live on in the summary now (and in the backup). One save: a process stopped halfway never leaves
        // a summary that holds facts still waiting to be folded again.
        db.LongMemories.RemoveRange(facts);
        await db.SaveChangesAsync(cancellationToken);
        return new Folded(summary, batch.Entries.Count, facts.Count);
    }
}
