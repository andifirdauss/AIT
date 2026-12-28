using System.Security.Cryptography;
using System.Text.Json;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadArtifacts
{
    private static bool StorageError(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException
        or ArgumentException or NotSupportedException or InvalidOperationException or CryptographicException or JsonException
        or System.Security.SecurityException or AppValidationException;
}
