using System.Globalization;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeReminder
{
    public async Task<bool> TryClaimAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            Directory.CreateDirectory(_directory);
            var path = Path.Combine(_directory, "last-reminder");
            // The lock lives outside the atomically replaced timestamp. A racing client skips its notice.
            using var gate = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            var now = clock.GetUtcNow().UtcTicks;
            if (File.Exists(path))
            {
                var saved = await File.ReadAllTextAsync(path, cancellationToken);
                if (long.TryParse(saved, CultureInfo.InvariantCulture, out var last) && now - last < Cooldown.Ticks)
                    return false;
            }
            var pending = path + ".tmp";
            try
            {
                await File.WriteAllTextAsync(pending, now.ToString(CultureInfo.InvariantCulture), cancellationToken);
                File.Move(pending, path, overwrite: true);
                return true;
            }
            finally { File.Delete(pending); }
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
