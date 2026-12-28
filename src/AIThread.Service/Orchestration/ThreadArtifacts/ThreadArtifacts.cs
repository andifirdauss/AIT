using AIThread.Common.IO;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace AIThread.Service.Orchestration;

public sealed class ThreadArtifactStorage
{
    public string Root { get; set; } = Path.Combine(AppStorage.Root, "thread-artifacts");
}

// One immutable file per version. Only IDs are visible on disk; listing decrypts just the metadata frame.
public sealed partial class ThreadArtifacts(IDataProtectionProvider protection, IActivityLogService activityLog,
    IOptions<ThreadArtifactStorage> storage) : IThreadArtifacts
{
    private const string Category = "thread-artifacts";
    private const long Reserve = 512L << 20;
    private const int ChunkSize = 1 << 20;
    private readonly string _root = storage.Value.Root;
}
