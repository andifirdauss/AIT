using AIThread.Common.Localization;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorAgent
{
    private async Task<EditAttempt> ApplyAsync(
        ExecutorJob job, string fullPath, ParsedEdit parsed, CancellationToken cancellationToken, TextFileState? expected = null)
    {
        // Other tasks may have edited this file since the executor read it; re-read under the lock.
        using var _ = await fileLocks.AcquireAsync(fullPath, cancellationToken);
        var applyStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        if (job.Plan.Direct && !CallSiteSearch.IsReadable(job.Scope, fullPath))
            return new(RecoveryCause.TargetConflict, Lang.T("Target edit langsung tidak lagi tersedia di proyek.", "The direct edit target is no longer available in the project."));
        var current = await TextFileIo.ReadAsync(fullPath, cancellationToken);
        if (expected is not null && current != expected)
            return new(RecoveryCause.Mismatch, "The target changed. Rebuild the entire edit from the latest file.", current);
        if (job.Task.IsCreate == current.Exists)
            return new(RecoveryCause.TargetConflict, Lang.T("Keberadaan file target tidak lagi sesuai dengan tindakan dalam rencana.",
                "The target's existence no longer matches the planned action."), current);
        if (job.Task.IsCreate && (parsed.Blocks.Count != 1 || !parsed.Blocks[0].IsWholeFile))
            return new(RecoveryCause.Format, "A create task requires one empty SEARCH block with the complete file in REPLACE.", current);
        var (blocks, unknown) = RestoreSecrets(job, current, parsed.Blocks);
        if (unknown.Count > 0)
            return new(RecoveryCause.Placeholder, "The blocks use secret placeholders AIT cannot write back. Copy placeholders exactly as shown, and never invent one.", current);

        var applied = EditApplier.Apply(current, blocks);
        // The applier's SEARCH preview may contain restored secrets. Never send it back or put it in a task error.
        if (!applied.Success)
        {
            var errors = applied.Errors.Select(error =>
            {
                var cut = error.IndexOf(" First SEARCH line:", StringComparison.Ordinal);
                return cut < 0 ? error : error[..cut];
            });
            return new(RecoveryCause.Mismatch, string.Join(" ", errors), current);
        }

        if (job.Workflow?.DocumentationOnly == true && Path.GetExtension(fullPath).Equals(".cs", StringComparison.OrdinalIgnoreCase)
            && (!current.Exists || !DocumentationEdit.PreservesCode(current.Content, applied.Content, cancellationToken)))
            return new(RecoveryCause.Mismatch, "Documentation-only task: keep executable code, string values and compiler directives unchanged. Edit only comments, #region, #endregion or whitespace.", current);

        // Once journaling starts the write and its snapshot must finish together, even on cancellation.
        cancellationToken.ThrowIfCancellationRequested();
        var journal = job.Journal;
        if (journal is not null) await journal.BeforeWriteAsync(fullPath);
        await TextFileIo.WriteAsync(fullPath, applied.Content, current, CancellationToken.None);
        if (journal is not null) await journal.AfterWriteAsync(fullPath);
        if (DispatchTiming.Current is { } timing) timing.ApplyMs += DispatchTiming.Elapsed(applyStarted);
        // The diff keeps the placeholders: it is shown in the report and stored with the thread.
        var diff = DiffBuilder.Build(job.Task.File, parsed.Blocks, applied.CreatesFile);
        var summary = parsed.Summary ?? Lang.T($"{(applied.CreatesFile ? "Membuat" : "Mengubah")} {job.Task.File} ({parsed.Blocks.Count} blok).", $"{(applied.CreatesFile ? "Creating" : "Changing")} {job.Task.File} ({parsed.Blocks.Count} block(s)).");
        return new(Outcome: new ExecutorOutcome(true, summary, diff, null, 0, 0));
    }
}
