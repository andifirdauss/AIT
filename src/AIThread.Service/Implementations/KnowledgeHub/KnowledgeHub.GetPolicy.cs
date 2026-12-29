using System.Text.Json;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private Policy GetPolicy()
    {
        var path = Path.Combine(_directory, "settings.json");
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var policy = JsonSerializer.Deserialize<Policy>(stream, Json);
            if (policy is { Revision: var revision, Options: not null } && revision != Guid.Empty) return policy;
            throw new JsonException();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return Unconfigured; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new AppValidationException(Lang.T("Tidak dapat membaca pengaturan Knowledge Hub lokal.", "Could not read local Knowledge Hub settings."));
        }
    }
}
