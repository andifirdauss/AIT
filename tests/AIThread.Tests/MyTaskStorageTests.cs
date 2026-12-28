using System.IO.Compression;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Workspace;

namespace AIThread.Tests;

public sealed class MyTaskStorageTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task Create_persists_task_and_attachment_across_reopen()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2025-01-01T00:00:00Z"));
        var service = new MyTaskService(_workspace.Root, time);
        var bytes = new byte[] { 0, 1, 2, 255 };
        using var input = new NonSeekableStream(new MemoryStream(bytes));

        var created = await service.CreateAsync(
            new MyTaskCreateRequest("message"),
            [new MyTaskAttachmentInput(1, "file.bin", "application/octet-stream", input)]);

        Assert.Equal(bytes.Length, created.Attachments.Single().SizeBytes);

        var reopened = new MyTaskService(_workspace.Root, time);
        var persisted = await reopened.GetAsync(created.Id);

        Assert.NotNull(persisted);
        Assert.Equal(created.Id, persisted.Id);
        Assert.Equal(bytes.Length, persisted.Attachments.Single().SizeBytes);

        var taskPath = Path.Combine(
            _workspace.Root, "tasks", created.Id.ToString("N"), "task.json");
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(taskPath));
        Assert.True(json.RootElement.TryGetProperty("createdAtUtc", out _));
        Assert.True(json.RootElement.TryGetProperty("attachments", out _));

        var download = await reopened.OpenAttachmentAsync(created.Id, created.Attachments.Single().Id);
        Assert.NotNull(download);
        using (download.Content)
        using (var output = new MemoryStream())
        {
            await download.Content.CopyToAsync(output);
            Assert.Equal(bytes, output.ToArray());
        }

        Assert.False(input.Disposed);
    }

    [Fact]
    public async Task Export_contains_stored_attachment_bytes()
    {
        var service = new MyTaskService(_workspace.Root);
        var bytes = new byte[] { 9, 8, 7, 0, 255 };
        using var input = new NonSeekableStream(new MemoryStream(bytes));
        var task = await service.CreateAsync(
            new MyTaskCreateRequest("export"),
            [new MyTaskAttachmentInput(1, "untrusted/name.bin", null, input)]);

        using var archive = new MemoryStream();
        Assert.True(await service.ExportAsync(archive, task.Id));
        archive.Position = 0;

        using var zip = new ZipArchive(archive, ZipArchiveMode.Read);
        var taskEntry = zip.GetEntry($"{task.Id:N}/task.json");
        var attachmentEntry = zip.GetEntry(
            $"{task.Id:N}/attachments/{task.Attachments.Single().Id:N}");
        Assert.NotNull(taskEntry);
        Assert.NotNull(attachmentEntry);

        using (var taskJsonStream = taskEntry.Open())
        using (var taskJson = JsonDocument.Parse(taskJsonStream))
        {
            var root = taskJson.RootElement;
            Assert.Equal(task.Id.ToString(), root.GetProperty("id").GetString());
            Assert.Equal(task.Status.ToString(), root.GetProperty("status").GetString());
            var attachment = root.GetProperty("attachments").EnumerateArray().Single();
            Assert.Equal(task.Attachments.Single().Id.ToString(), attachment.GetProperty("id").GetString());
            Assert.Equal(task.Attachments.Single().Slot, attachment.GetProperty("slot").GetInt32());
            Assert.Equal(task.Attachments.Single().FileName, attachment.GetProperty("fileName").GetString());
            Assert.Equal(task.Attachments.Single().ContentType, attachment.GetProperty("contentType").GetString());
            Assert.Equal(task.Attachments.Single().SizeBytes, attachment.GetProperty("sizeBytes").GetInt64());
        }

        using var stored = new MemoryStream();
        using (var entryStream = attachmentEntry.Open())
            await entryStream.CopyToAsync(stored);
        Assert.Equal(bytes, stored.ToArray());

        var download = await service.OpenAttachmentAsync(task.Id, task.Attachments.Single().Id);
        Assert.NotNull(download);
        using (download.Content)
        using (var original = new MemoryStream())
        {
            await download.Content.CopyToAsync(original);
            Assert.Equal(stored.ToArray(), original.ToArray());
        }
    }

    [Fact]
    public async Task Export_with_canceled_token_on_empty_store_leaves_destination_untouched()
    {
        var service = new MyTaskService(_workspace.Root);
        using var destination = new MemoryStream();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ExportAsync(destination, cancellationToken: cts.Token));

        Assert.Equal(cts.Token, exception.CancellationToken);
        Assert.True(destination.CanWrite);
        Assert.Equal(0, destination.Length);
    }

    [Fact]
    public async Task Failed_attachment_read_leaves_store_usable()
    {
        var service = new MyTaskService(_workspace.Root);
        using var valid = new MemoryStream([1, 2, 3]);
        using var failing = new ThrowOnReadStream();
        await Assert.ThrowsAsync<MyTaskValidationException>(() =>
            service.CreateAsync(
                new MyTaskCreateRequest("failed"),
                [
                    new MyTaskAttachmentInput(1, "good.bin", null, valid),
                    new MyTaskAttachmentInput(2, "bad.bin", null, failing)
                ]));

        var reopened = new MyTaskService(_workspace.Root);
        Assert.Empty(await reopened.ListAsync());
        var created = await reopened.CreateAsync(new MyTaskCreateRequest("retry"));
        Assert.NotNull(await service.GetAsync(created.Id));
    }

    [Fact]
    public async Task Oversized_stream_is_rejected_without_buffering_entire_input()
    {
        var service = new MyTaskService(_workspace.Root);
        using var oversized = new GeneratedStream(MyTaskService.MaxAttachmentBytes + 1);

        using var valid = new MemoryStream([1, 2, 3]);
        await Assert.ThrowsAsync<MyTaskValidationException>(() =>
            service.CreateAsync(
                new MyTaskCreateRequest("large"),
                [
                    new MyTaskAttachmentInput(1, "good.bin", null, valid),
                    new MyTaskAttachmentInput(2, "large.bin", null, oversized)
                ]));

        var reopened = new MyTaskService(_workspace.Root);
        Assert.Empty(await reopened.ListAsync());
        var created = await reopened.CreateAsync(new MyTaskCreateRequest("usable"));
        Assert.NotNull(await service.GetAsync(created.Id));
    }

    [Fact]
    public async Task Manual_selection_of_the_current_status_disables_auto_without_recompleting_the_task()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        IMyTaskService tasks = new MyTaskService(_workspace.Root, time);
        var thread = Guid.NewGuid();
        var task = await tasks.CreateAsync(new("review", ThreadId: thread));
        Assert.False(await tasks.ApplyAutoStatusAsync(task.Id, thread, MyTaskStatus.Done));
        await tasks.UpdateMetadataAsync(task.Id, new(AutoStatus: new(true)));
        Assert.True(await tasks.ApplyAutoStatusAsync(task.Id, thread, MyTaskStatus.Done));
        var completedAt = time.GetUtcNow();

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(await tasks.ApplyAutoStatusAsync(task.Id, thread, MyTaskStatus.Done));
        Assert.Equal(completedAt, (await tasks.GetAsync(task.Id))!.UpdatedAtUtc);
        await tasks.UpdateStatusAsync(task.Id, MyTaskStatus.Done);
        Assert.False(await tasks.ApplyAutoStatusAsync(task.Id, thread, MyTaskStatus.InProgress));

        var persisted = await new MyTaskService(_workspace.Root).GetAsync(task.Id);
        Assert.NotNull(persisted);
        Assert.False(persisted.AutoStatus);
        Assert.Equal(MyTaskStatus.Done, persisted.Status);
        Assert.Equal(completedAt, persisted.CompletedAtUtc);
        Assert.Equal(time.GetUtcNow(), persisted.UpdatedAtUtc);
    }

    [Fact]
    public async Task Late_updates_cannot_follow_an_old_thread_or_override_a_manual_choice()
    {
        IMyTaskService tasks = new MyTaskService(_workspace.Root);
        var first = Guid.NewGuid();
        var next = Guid.NewGuid();
        var task = await tasks.CreateAsync(new("review", ThreadId: first));
        await tasks.UpdateMetadataAsync(task.Id, new(AutoStatus: new(true)));
        Assert.True(await tasks.ApplyAutoStatusAsync(task.Id, first, MyTaskStatus.Waiting));
        await tasks.UpdateMetadataAsync(task.Id, new(ThreadId: new(next)));
        Assert.False(await tasks.ApplyAutoStatusAsync(task.Id, first, MyTaskStatus.Done));
        await tasks.UpdateMetadataAsync(task.Id, new(AutoStatus: new(false)));
        Assert.False(await tasks.ApplyAutoStatusAsync(task.Id, next, MyTaskStatus.Done));
        Assert.Equal(MyTaskStatus.Waiting, (await tasks.GetAsync(task.Id))!.Status);

        IMyTaskService reopened = new MyTaskService(_workspace.Root);
        await tasks.UpdateMetadataAsync(task.Id, new(AutoStatus: new(true)));
        await Task.WhenAll(tasks.ApplyAutoStatusAsync(task.Id, next, MyTaskStatus.Done),
            reopened.UpdateStatusAsync(task.Id, MyTaskStatus.InProgress));
        var result = await tasks.GetAsync(task.Id);
        Assert.NotNull(result);
        Assert.Equal(MyTaskStatus.InProgress, result.Status);
        Assert.False(result.AutoStatus);
        Assert.Null(result.CompletedAtUtc);
    }

    [Fact]
    public async Task Concurrent_updates_preserve_independent_changes()
    {
        var service1 = new MyTaskService(_workspace.Root);
        var task = await service1.CreateAsync(new MyTaskCreateRequest("concurrent"));
        var service2 = new MyTaskService(_workspace.Root);

        await Task.WhenAll(
            service1.UpdateMetadataAsync(
                task.Id,
                new MyTaskMetadataPatch(Title: new MyTaskChange<string?>("updated"))),
            service2.UpdateStatusAsync(task.Id, MyTaskStatus.InProgress));

        var persisted = await new MyTaskService(_workspace.Root).GetAsync(task.Id);
        Assert.NotNull(persisted);
        Assert.Equal("updated", persisted.Title);
        Assert.Equal(MyTaskStatus.InProgress, persisted.Status);
    }

    [Fact]
    public async Task Grouping_search_reopen_and_status_mutations_work()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2025-01-01T00:00:00Z"));
        var service1 = new MyTaskService(_workspace.Root, time);
        var service2 = new MyTaskService(_workspace.Root, time);
        var repository = new MyTaskClassification("repo");
        var first = await service1.CreateAsync(new MyTaskCreateRequest("Alpha task", Classification: repository));
        var second = await service2.CreateAsync(new MyTaskCreateRequest(
            "Beta task", Classification: new MyTaskClassification("repo", "app")));
        var third = await service1.CreateAsync(new MyTaskCreateRequest(
            "Gamma task", Classification: new MyTaskClassification("repo", "other-app")));
        var unclassified = await service1.CreateAsync(new MyTaskCreateRequest("Unclassified task"));

        var repositoryOnly = Assert.Single(await service1.ListAsync(
            new MyTaskQuery(RepositoryKey: "repo", RepositoryOnly: true)));
        Assert.Equal(first.Id, repositoryOnly.Id);
        var appTask = Assert.Single(await service1.ListAsync(
            new MyTaskQuery(RepositoryKey: "repo", ProjectSubpath: "app")));
        Assert.Equal(second.Id, appTask.Id);
        var otherAppTask = Assert.Single(await service1.ListAsync(
            new MyTaskQuery(RepositoryKey: "repo", ProjectSubpath: "other-app")));
        Assert.Equal(third.Id, otherAppTask.Id);
        Assert.Single(await service1.ListAsync(new MyTaskQuery(UnclassifiedOnly: true)));
        Assert.Single(await service1.ListAsync(new MyTaskQuery(Search: "aLpHa")));

        time.Advance(TimeSpan.FromMinutes(1));
        var done = await service1.UpdateStatusAsync(first.Id, MyTaskStatus.Done);
        Assert.NotNull(done);
        Assert.Equal(time.GetUtcNow(), done.UpdatedAtUtc);
        Assert.Equal(time.GetUtcNow(), done.CompletedAtUtc);
        Assert.Equal(3, await service1.CountOpenAsync());

        time.Advance(TimeSpan.FromMinutes(1));
        var reopened = await service2.UpdateStatusAsync(first.Id, MyTaskStatus.InProgress);
        Assert.NotNull(reopened);
        Assert.Equal(time.GetUtcNow(), reopened.UpdatedAtUtc);
        Assert.Null(reopened.CompletedAtUtc);
        Assert.Equal(4, await service1.CountOpenAsync());

        var persisted = await new MyTaskService(_workspace.Root, time).ListAsync();
        Assert.Contains(persisted, task => task.Id == second.Id);
        Assert.Contains(persisted, task => task.Id == unclassified.Id);
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan amount) => _utcNow += amount;
    }

    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        public bool Disposed { get; private set; }

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Disposed = true;
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class ThrowOnReadStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new IOException("read failed");

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("read failed"));
    }

    private sealed class GeneratedStream(long length) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Min(count, length - _position);
            Array.Clear(buffer, offset, read);
            _position += read;
            return read;
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = (int)Math.Min(buffer.Length, length - _position);
            buffer.Span[..read].Clear();
            _position += read;
            return ValueTask.FromResult(read);
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }
}
