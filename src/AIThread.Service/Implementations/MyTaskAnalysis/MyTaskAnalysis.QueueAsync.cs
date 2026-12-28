using AIThread.Common.DTOs;
using AIThread.Common.Images;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskAnalysis
{
    public async Task<MyTaskDto> QueueAsync(MyTaskDto task, IReadOnlyList<Guid> attachmentIds, CancellationToken cancellationToken, bool includeFollowUpNotes = false)
    {
        var followUpNotes = includeFollowUpNotes ? task.FollowUpNotes : null;
        if (includeFollowUpNotes && string.IsNullOrWhiteSpace(followUpNotes))
            throw new AppValidationException(Lang.T("Simpan catatan tindak lanjut sebelum menganalisis ulang.", "Save follow-up notes before reanalyzing."));

        var ids = attachmentIds.Distinct().ToArray();
        if (ids.Length > PromptImages.MaxCount) throw new AppValidationException(PromptImages.TooMany);
        foreach (var id in ids)
        {
            if (task.Attachments.FirstOrDefault(a => a.Id == id) is not { } attachment || attachment.SizeBytes > PromptImages.MaxBytes)
                throw new AppValidationException(Lang.T("Lampiran tidak tersedia atau terlalu besar untuk analisis.", "An attachment is missing or too large for analysis."));
            await ReadInputAsync(task.Id, attachment, validateOnly: true, cancellationToken);
        }
        if (!pending.TryAdd(task.Id, MyTaskAnalysisState.Queued)) return Current(task);
        if (jobs.Writer.TryWrite(new(task.Id, ids, followUpNotes))) return Current(task);
        pending.TryRemove(task.Id, out _);
        throw new AppValidationException(Lang.T("Antrean analisis penuh. Coba lagi nanti.", "The analysis queue is full. Try again later."));
    }
}
