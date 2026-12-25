using AIThread.Common.Entities;

namespace AIThread.Service.Memory;

public sealed partial class ModuleSummaryWriter
{
    // Replay the suffix from the first restored change through the published watermark before taking newer work.
    // The published state also holds migrated facts and merged summaries that no longer exist as separate rows.
    private static ChangeBatch Batch(List<LongMemory> due, IReadOnlySet<Guid> gone, DateTime watermark, Replay replay)
    {
        bool Present(LongMemory entry) => entry.SourceThreadId is not { } thread || !gone.Contains(thread);
        var start = due.FindIndex(m => m.PromotedAt <= watermark && replay.Skipped.Contains(m.Id) && Present(m));
        if (start < 0)
        {
            var changes = due.Where(m => m.PromotedAt > watermark && Present(m)).Take(MaxChangesPerCall).ToList();
            if (changes.Count > 0)
            {
                // Also remember any entries left over when the batch ends in the middle of a timestamp.
                foreach (var entry in due.Where(m => m.PromotedAt > watermark && m.PromotedAt <= changes[^1].PromotedAt))
                    if (!changes.Contains(entry)) replay.Skipped.Add(entry.Id);
            }
            return new ChangeBatch(changes, false, null);
        }

        var entries = due.Skip(start).TakeWhile(m => m.PromotedAt <= watermark).ToList();
        foreach (var missing in entries.Where(m => !Present(m))) replay.Skipped.Add(missing.Id);
        entries.RemoveAll(m => !Present(m));
        var previous = replay.Draft is { } draft && draft.Processed.Length < entries.Count
            && draft.Processed.SequenceEqual(entries.Take(draft.Processed.Length).Select(m => m.Id)) ? draft : null;
        return new ChangeBatch(entries, true, previous);
    }
}
