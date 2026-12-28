using System.Text.Json;
using System.Text.Json.Serialization;
using AIThread.Common.DTOs;
using AIThread.Common.IO;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskService : IMyTaskService
{
    public const int MaxMessageChars = 100_000;
    private const int MaxTitleChars = 160;
    public const int MaxAttachments = 10;
    public const long MaxAttachmentBytes = 26214400L;
    public const long MaxTotalAttachmentBytes = 52428800L;

    private readonly string _root;
    private readonly TimeProvider _timeProvider;

    private string TasksRoot => Path.Combine(_root, "tasks");

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    public MyTaskService(string? storageRoot = null, TimeProvider? timeProvider = null)
    {
        _root = Path.GetFullPath(storageRoot ?? Path.Combine(AppStorage.Root, "my-tasks"));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private string TaskDirectory(Guid id) =>
        Path.Combine(TasksRoot, id.ToString("N"));

    private string AttachmentPath(Guid id, Guid attachmentId) =>
        Path.Combine(TaskDirectory(id), "attachments", attachmentId.ToString("N"));

    private async Task<MyTaskDto?> ReadTaskAsync(Guid id, CancellationToken cancellationToken)
    {
        var path = Path.Combine(TaskDirectory(id), "task.json");
        FileStream stream;
        try
        {
            stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                4096,
                FileOptions.Asynchronous);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        await using (stream)
        {
            var task = await JsonSerializer.DeserializeAsync<MyTaskDto>(
                stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            if (task is null || task.Id != id)
                throw new JsonException($"Task data does not match ID {id}.");
            return task;
        }
    }

    private static async Task WriteTaskJsonAsync(
        string path,
        MyTaskDto task,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            4096,
            FileOptions.Asynchronous);
        await JsonSerializer.SerializeAsync(stream, task, JsonOptions, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    private static MyTaskClassification? NormalizeClassification(MyTaskClassification? classification)
    {
        if (classification is null)
            return null;

        var repositoryKey = classification.RepositoryKey?.Trim();
        if (string.IsNullOrWhiteSpace(repositoryKey))
            throw Validation("InvalidClassification", "Kunci repositori wajib diisi.", "Repository key is required.");

        string? subpath = classification.ProjectSubpath?.Trim();
        if (!string.IsNullOrEmpty(subpath))
        {
            subpath = subpath.Replace('\\', '/');
            if (subpath.StartsWith('/') ||
                (subpath.Length >= 2 && char.IsLetter(subpath[0]) && subpath[1] == ':') ||
                subpath.Any(char.IsControl))
                throw Validation("InvalidClassification", "Subpath proyek tidak valid.", "Project subpath is invalid.");

            var segments = subpath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(segment => segment is "." or ".."))
                throw Validation("InvalidClassification", "Subpath proyek tidak valid.", "Project subpath is invalid.");

            subpath = segments.Length == 0 ? null : string.Join('/', segments);
        }
        else
        {
            subpath = null;
        }

        if (classification.ProjectId == Guid.Empty)
            throw Validation("InvalidClassification", "ID proyek tidak valid.", "Project ID is invalid.");

        return new MyTaskClassification(repositoryKey, subpath, classification.ProjectId);
    }

    private static string? NormalizeSourceUrl(string? sourceUrl)
    {
        var normalized = sourceUrl?.Trim();
        if (string.IsNullOrEmpty(normalized))
            return null;

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
            throw Validation("InvalidSourceUrl", "URL sumber harus berupa URL HTTP atau HTTPS yang valid.", "Source URL must be a valid HTTP or HTTPS URL.");

        return normalized;
    }

    private static Guid? NormalizeThreadId(Guid? threadId)
    {
        if (threadId == Guid.Empty)
            throw Validation("InvalidThreadId", "ID thread tidak valid.", "Thread ID is invalid.");
        return threadId;
    }

    private static string ResolveTitle(string? title, string message)
    {
        var normalized = title?.Trim();
        if (!string.IsNullOrWhiteSpace(normalized))
            return normalized;

        var span = message.AsSpan().TrimStart();
        var newline = span.IndexOfAny('\r', '\n');
        if (newline >= 0) span = span[..newline].TrimEnd();
        if (span.IsEmpty) return Lang.T("Tugas tanpa judul", "Untitled task");
        if (span.Length <= MaxTitleChars) return span.ToString();
        var end = char.IsHighSurrogate(span[MaxTitleChars - 1]) ? MaxTitleChars - 1 : MaxTitleChars;
        return string.Concat(span[..end], "…");
    }

    private static MyTaskValidationException Validation(string code, string messageId, string messageEn) =>
        new(code, messageId, messageEn);

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
