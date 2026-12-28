using System.IO.Compression;
using System.Text.Json;
using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskService
{
    public async Task<MyTaskDto?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(TasksRoot) || !HasCanonicalTaskDirectory(id))
            return null;

        return await ReadTaskAsync(id, cancellationToken);
    }

    public async Task<IReadOnlyList<MyTaskDto>> ListAsync(
        MyTaskQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        if (query?.Status is { } status && !Enum.IsDefined(status))
            throw Validation("InvalidStatus", "Status tidak valid.", "Invalid status.");

        var normalizedSubpath = query?.ProjectSubpath is null
            ? null
            : NormalizeClassification(new MyTaskClassification("_", query.ProjectSubpath))?.ProjectSubpath;
        var search = query?.Search?.Trim();
        var tasks = new List<MyTaskDto>();

        if (!Directory.Exists(TasksRoot))
            return tasks;

        foreach (var directory in Directory.EnumerateDirectories(TasksRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(directory);
            if (!Guid.TryParseExact(name, "N", out var id) ||
                !string.Equals(name, id.ToString("N"), StringComparison.Ordinal))
                continue;

            var task = await ReadTaskAsync(id, cancellationToken);
            if (task is null || !Matches(task, query, search, normalizedSubpath))
                continue;

            tasks.Add(task);
        }

        return tasks
            .OrderByDescending(task => task.CreatedAtUtc)
            .ThenBy(task => task.Id)
            .ToArray();
    }

    public async Task<int> CountOpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(TasksRoot)) return 0;
        var count = 0;
        foreach (var directory in Directory.EnumerateDirectories(TasksRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Guid.TryParseExact(Path.GetFileName(directory), "N", out var id) &&
                await ReadTaskAsync(id, cancellationToken) is { Status: not MyTaskStatus.Done }) count++;
        }
        return count;
    }

    public async Task<MyTaskAttachmentDownload?> OpenAttachmentAsync(
        Guid id,
        Guid attachmentId,
        CancellationToken cancellationToken = default)
    {
        var task = await GetAsync(id, cancellationToken);
        var attachment = task?.Attachments.FirstOrDefault(item => item.Id == attachmentId);
        if (attachment is null)
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        var stream = new FileStream(
            AttachmentPath(id, attachmentId),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return new MyTaskAttachmentDownload(attachment, stream);
    }

    public async Task<bool> ExportAsync(
        Stream destination,
        Guid? id = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<MyTaskDto> tasks;
        if (id is { } taskId)
        {
            var task = await GetAsync(taskId, cancellationToken);
            if (task is null)
                return false;
            tasks = new[] { task };
        }
        else
        {
            tasks = await ListAsync(cancellationToken: cancellationToken);
        }

        using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var task in tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var taskPrefix = task.Id.ToString("N");
            var jsonEntry = archive.CreateEntry($"{taskPrefix}/task.json");
            await using (var jsonStream = jsonEntry.Open())
            {
                await JsonSerializer.SerializeAsync(jsonStream, task, JsonOptions, cancellationToken);
            }

            foreach (var attachment in task.Attachments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = archive.CreateEntry(
                    $"{taskPrefix}/attachments/{attachment.Id:N}");
                await using var entryStream = entry.Open();
                await using var fileStream = new FileStream(
                    AttachmentPath(task.Id, attachment.Id),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                await fileStream.CopyToAsync(entryStream, 81920, cancellationToken);
            }
        }

        return true;
    }

    private bool HasCanonicalTaskDirectory(Guid id)
    {
        var expected = id.ToString("N");
        return Directory.EnumerateDirectories(TasksRoot)
            .Any(directory => string.Equals(
                Path.GetFileName(directory),
                expected,
                StringComparison.Ordinal));
    }

    private static bool Matches(
        MyTaskDto task,
        MyTaskQuery? query,
        string? search,
        string? normalizedSubpath)
    {
        if (query is null)
            return true;

        var classification = task.Classification;
        if (query.Status is { } status && task.Status != status)
            return false;
        if (query.UnclassifiedOnly && classification is not null)
            return false;
        if (query.RepositoryOnly &&
            (classification is null ||
             classification.ProjectSubpath is not null ||
             classification.ProjectId is not null))
            return false;
        if (query.RepositoryKey is not null &&
            (classification is null ||
             !string.Equals(
                 classification.RepositoryKey,
                 query.RepositoryKey.Trim(),
                 StringComparison.OrdinalIgnoreCase)))
            return false;
        if (normalizedSubpath is not null &&
            (classification is null ||
             !string.Equals(
                 classification.ProjectSubpath,
                 normalizedSubpath,
                 StringComparison.Ordinal)))
            return false;
        if (query.ProjectId is { } projectId &&
            classification?.ProjectId != projectId)
            return false;
        if (search is not null &&
            !Contains(task.Title, search) &&
            !Contains(task.Message, search) &&
            !Contains(classification?.RepositoryKey, search) &&
            !Contains(classification?.ProjectSubpath, search) &&
            !Contains(classification?.ProjectId?.ToString("D"), search))
            return false;

        return true;
    }

    private static bool Contains(string? value, string search) =>
        value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
}
