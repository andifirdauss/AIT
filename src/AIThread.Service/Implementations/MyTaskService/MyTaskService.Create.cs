using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskService
{
    public async Task<MyTaskDto> CreateAsync(
        MyTaskCreateRequest request,
        IReadOnlyList<MyTaskAttachmentInput>? attachments = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var inputs = attachments ?? Array.Empty<MyTaskAttachmentInput>();
        if (request.Message.Length > MaxMessageChars)
            throw Validation("MessageTooLong", "Catatan terlalu panjang.", "The note is too long.");
        if (string.IsNullOrWhiteSpace(request.Message) && inputs.Count == 0)
        {
            throw new MyTaskValidationException("EmptyTask", "Tugas memerlukan pesan atau lampiran.", "A task needs a message or an attachment.");
        }

        if (inputs.Count > MaxAttachments)
        {
            throw new MyTaskValidationException("TooManyAttachments", "Terlalu banyak lampiran.", "Too many attachments.");
        }

        var slots = new HashSet<int>();
        foreach (var input in inputs)
        {
            if (input is null || input.Slot <= 0 || !slots.Add(input.Slot) ||
                string.IsNullOrWhiteSpace(input.FileName) || input.Content is null || !input.Content.CanRead)
            {
                throw new MyTaskValidationException("InvalidAttachment", "Lampiran tidak valid.", "An attachment is invalid.");
            }
        }

        var classification = NormalizeClassification(request.Classification);
        var sourceUrl = NormalizeSourceUrl(request.SourceUrl);
        var threadId = NormalizeThreadId(request.ThreadId);
        var title = ResolveTitle(request.Title, request.Message);

        var taskId = Guid.NewGuid();
        var stageId = Guid.NewGuid();
        var stageDirectory = Path.Combine(_root, "staging", stageId.ToString("N"));
        var taskDirectory = TaskDirectory(taskId);
        var now = _timeProvider.GetUtcNow();
        var attachmentDtos = new List<MyTaskAttachmentDto>(inputs.Count);
        long totalBytes = 0;
        var published = false;

        try
        {
            Directory.CreateDirectory(stageDirectory);
            var attachmentDirectory = Path.Combine(stageDirectory, "attachments");
            Directory.CreateDirectory(attachmentDirectory);

            foreach (var input in inputs.OrderBy(item => item.Slot))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var attachmentId = Guid.NewGuid();
                var destinationPath = Path.Combine(attachmentDirectory, attachmentId.ToString("N"));
                long size = 0;
                var buffer = new byte[81920];

                await using (var destination = new FileStream(
                    destinationPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    buffer.Length,
                    FileOptions.Asynchronous))
                {
                    while (true)
                    {
                        int read;
                        try
                        {
                            read = await input.Content.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (
                            exception is IOException or InvalidOperationException or NotSupportedException)
                        {
                            throw new MyTaskValidationException(
                                "AttachmentReadFailed",
                                "Lampiran tidak dapat dibaca.",
                                "The attachment could not be read.");
                        }

                        if (read == 0)
                        {
                            break;
                        }

                        if (size + read > MaxAttachmentBytes)
                        {
                            throw new MyTaskValidationException(
                                "AttachmentTooLarge",
                                "Ukuran lampiran melebihi batas.",
                                "An attachment exceeds the size limit.");
                        }

                        if (totalBytes + read > MaxTotalAttachmentBytes)
                        {
                            throw new MyTaskValidationException(
                                "TotalAttachmentsTooLarge",
                                "Ukuran total lampiran melebihi batas.",
                                "Attachments exceed the total size limit.");
                        }

                        await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        size += read;
                        totalBytes += read;
                    }

                    await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                    destination.Flush(flushToDisk: true);
                }

                attachmentDtos.Add(new MyTaskAttachmentDto(
                    attachmentId,
                    input.Slot,
                    input.FileName,
                    input.ContentType,
                    size));
            }

            var task = new MyTaskDto(
                taskId,
                request.Message,
                title,
                MyTaskStatus.New,
                now,
                now,
                null,
                request.FollowUpNotes,
                sourceUrl,
                threadId,
                classification,
                attachmentDtos,
                null);

            await WriteTaskJsonAsync(Path.Combine(stageDirectory, "task.json"), task, cancellationToken).ConfigureAwait(false);

            Directory.CreateDirectory(Path.GetDirectoryName(taskDirectory)!);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(stageDirectory, taskDirectory);
            published = true;
            return task;
        }
        finally
        {
            if (!published)
            {
                TryDeleteDirectory(stageDirectory);
            }
        }
    }
}
