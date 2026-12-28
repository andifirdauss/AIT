using System.Text.Json;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskAnalysis
{
    public async Task SaveSettingsAsync(MyTaskAnalysisSettings settings, CancellationToken cancellationToken)
    {
        await settingsLock.WaitAsync(cancellationToken);
        var temporary = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(settings), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, settingsPath, overwrite: true);
        }
        finally
        {
            settingsLock.Release();
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
