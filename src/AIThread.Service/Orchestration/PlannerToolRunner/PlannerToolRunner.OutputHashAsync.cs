using System.Security.Cryptography;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private static async Task<string?> OutputHashAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var input = File.OpenRead(path);
            return Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }
}
