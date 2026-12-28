using AIThread.Common.DTOs;
using AIThread.Common.Images;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskAnalysis
{
    private sealed record AttachmentInput(ImageAttachment? Image = null, string? Text = null);

    private async Task<AttachmentInput> ReadInputAsync(Guid taskId, MyTaskAttachmentDto attachment, bool validateOnly, CancellationToken cancellationToken)
    {
        if (await tasks.OpenAttachmentAsync(taskId, attachment.Id, cancellationToken) is not { } download)
            throw new AppValidationException(Lang.T("Lampiran tidak ditemukan.", "Attachment not found."));
        await using var content = download.Content;
        var header = new byte[12];
        var read = await content.ReadAtLeastAsync(header, header.Length, false, cancellationToken);
        var media = PromptImages.DetectMediaType(header.AsSpan(0, read));
        if (media is not null)
        {
            if (validateOnly) return new();
            content.Position = 0;
            var bytes = new byte[checked((int)attachment.SizeBytes)];
            await content.ReadExactlyAsync(bytes, cancellationToken);
            return new(new ImageAttachment(media, Convert.ToBase64String(bytes)));
        }
        if (attachment.SizeBytes is > 0 and <= 32_768 && Path.GetExtension(attachment.FileName).ToLowerInvariant() is ".txt" or ".log" or ".md" or ".csv" or ".json")
        {
            content.Position = 0;
            using var reader = new StreamReader(content, new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            try
            {
                var text = await reader.ReadToEndAsync(cancellationToken);
                if (!text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                    return new(Text: validateOnly ? null : secrets.RedactFile(attachment.FileName, text));
            }
            catch (System.Text.DecoderFallbackException) { }
        }
        throw new AppValidationException(Lang.T("Analisis menerima PNG, JPEG, GIF, WebP hingga 6 MiB atau file teks UTF-8 yang didukung hingga 32 KiB.",
            "Analysis accepts PNG, JPEG, GIF or WebP up to 6 MiB, or supported UTF-8 text files up to 32 KiB."));
    }
}
