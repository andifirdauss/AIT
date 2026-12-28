using System.Text.Json;
using AIThread.Service.Interfaces;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskAnalysis
{
    private MyTaskAnalysisSettings ReadSettings()
    {
        try
        {
            using var stream = new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<MyTaskAnalysisSettings>(stream) ?? new();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning("My Tasks analysis settings unavailable ({ErrorType}).", ex.GetType().Name);
            return new();
        }
    }
}
