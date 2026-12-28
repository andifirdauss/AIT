using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Service.Databases;
using Microsoft.AspNetCore.DataProtection;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadArtifacts
{
    // Chunk zero is metadata. Per-chunk purposes authenticate order; the protected length catches truncation.
    private static async Task WriteAsync(FileStream output, IDataProtector protector, ThreadArtifactDto version, byte[]? content, FileStream? input)
    {
        var size = new byte[sizeof(int)];
        long sequence = 0;
        async Task FrameAsync(byte[] plain)
        {
            var data = protector.CreateProtector(FormattableString.Invariant($"frame:{sequence++}")).Protect(plain);
            BitConverter.TryWriteBytes(size, data.Length);
            await output.WriteAsync(size);
            await output.WriteAsync(data);
        }

        await FrameAsync(JsonSerializer.SerializeToUtf8Bytes(version));
        if (content is { Length: <= ChunkSize })
        {
            if (content.Length != 0) await FrameAsync(content);
            return;
        }

        byte[]? chunk = null;
        for (long offset = 0; offset < version.Bytes; offset += ChunkSize)
        {
            var count = (int)Math.Min(ChunkSize, version.Bytes - offset);
            if (chunk?.Length != count) chunk = new byte[count];
            if (content is null) await input!.ReadExactlyAsync(chunk);
            else content.AsSpan((int)offset, count).CopyTo(chunk);
            if (offset != 0 && offset % (16 * ChunkSize) == 0) DiskSpace.Ensure(output.Name, version.Bytes - offset, Reserve, "the output backup");
            await FrameAsync(chunk);
        }
    }
}
