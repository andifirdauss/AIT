using System.Security.Cryptography;
using System.Text.Json;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static string PolicyHash(WorkspaceScope scope) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope.Secrets)));
}
