using System.Text;
using System.Text.RegularExpressions;
using AIThread.Common.Images;
using AIThread.Common.Localization;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Security;

namespace AIThread.API.Infrastructure;

public sealed record TaskReplyAttachment(int Slot, string FileName, string Data);

// Reply files belong to this turn only. Keep text out of the stored prompt and number images in reading order.
internal static partial class TaskReplyFiles
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".md", ".csv", ".json", ".sql", ".cs", ".js", ".ts", ".html", ".css", ".xml", ".cshtml", ".py", ".yaml", ".yml"
    };

    [GeneratedRegex(@"\[(?:Image|Gambar|File|Attachment|Lampiran) #(\d+)(?:: [^\]\r\n]*)?\]")]
    private static partial Regex Marker();

    internal static (string Prompt, string? Context, List<ImageAttachment>? Images) Read(
        string message, IReadOnlyList<TaskReplyAttachment>? files, ISecretGuard secrets)
    {
        if (files is not { Count: > 0 }) return (message, null, null);
        if (files.Count > MyTaskService.MaxAttachments) throw InvalidFile();
        var bySlot = new Dictionary<int, TaskReplyAttachment>();
        foreach (var file in files)
        {
            if (file is null || file.Slot <= 0 || !bySlot.TryAdd(file.Slot, file) ||
                string.IsNullOrWhiteSpace(file.FileName) || file.FileName.Length > 255 || file.FileName.Any(char.IsControl) ||
                file.FileName.IndexOfAny(['/', '\\', ':']) >= 0 || file.FileName.StartsWith(".env", StringComparison.OrdinalIgnoreCase) ||
                SecretPaths.IsProtected(file.FileName, null, null) || string.IsNullOrEmpty(file.Data) || file.Data.Length > 4 * (PromptImages.MaxBytes / 3))
                throw InvalidFile();
        }

        List<ImageAttachment>? images = null;
        StringBuilder? context = null;
        var textBytes = 0;
        var replacements = new Dictionary<int, string>();
        var prompt = Marker().Replace(message, match =>
        {
            if (!int.TryParse(match.Groups[1].Value, out var slot) || !bySlot.TryGetValue(slot, out var file)) return match.Value;
            if (replacements.TryGetValue(slot, out var marker)) return marker;
            byte[] bytes;
            try { bytes = Convert.FromBase64String(file.Data); }
            catch (FormatException) { throw InvalidFile(); }
            if (PromptImages.DetectMediaType(bytes) is { } media)
            {
                if (match.Value != $"[Image #{slot}]" && match.Value != $"[Gambar #{slot}]") throw InvalidFile();
                images ??= [];
                if (images.Count >= PromptImages.MaxCount) throw new AppValidationException(PromptImages.TooMany);
                images.Add(new(media, file.Data));
                marker = $"[Image #{images.Count}]";
            }
            else
            {
                if (bytes.Length is 0 or > 32768 || (textBytes += bytes.Length) > 65536 ||
                    !TextExtensions.Contains(Path.GetExtension(file.FileName)) || !match.Value.StartsWith("[File #", StringComparison.Ordinal))
                    throw InvalidFile();
                string text;
                try { text = Utf8.GetString(bytes); }
                catch (DecoderFallbackException) { throw InvalidFile(); }
                if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) throw InvalidFile();
                marker = $"[File #{slot}: {file.FileName.Replace('[', ' ').Replace(']', ' ')}]";
                if (match.Value != marker) throw InvalidFile();
                context ??= new StringBuilder();
                context.AppendLine(marker).AppendLine(secrets.RedactFile(file.FileName, text)).AppendLine();
            }
            replacements.Add(slot, marker);
            return marker;
        });
        if (replacements.Count != files.Count) throw InvalidFile();
        return (prompt, context?.ToString(), images);
    }

    private static AppValidationException InvalidFile() => new(Lang.T(
        "Periksa penanda dan isi lampiran. Gunakan gambar hingga 6 MiB atau teks UTF-8 hingga 32 KiB per file (total 64 KiB), tanpa file kredensial.",
        "Check attachment markers and contents. Use images up to 6 MiB or UTF-8 text up to 32 KiB per file (64 KiB total), without credential files."));
}
