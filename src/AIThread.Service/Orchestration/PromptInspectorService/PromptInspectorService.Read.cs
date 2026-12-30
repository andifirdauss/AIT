using System.Security.Cryptography;
using System.Text.Json;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.AspNetCore.DataProtection;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService
{
    // Callers hold _gate. A damaged store is not silently treated as permission to reactivate legacy instructions.
    private Dictionary<Guid, NodeRevisions> Read()
    {
        if (_saved is not null) return _saved;
        try
        {
            using var file = File.OpenRead(_file);
            using var reader = new StreamReader(file);
            return _saved = JsonSerializer.Deserialize<Dictionary<Guid, NodeRevisions>>(_protector.Unprotect(reader.ReadToEnd()), Json)
                ?? throw new JsonException();
        }
        catch (FileNotFoundException) { return _saved = []; }
        catch (DirectoryNotFoundException) { return _saved = []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            throw new AppValidationException(Lang.T("Revisi prompt lokal tidak dapat dibaca. Periksa penyimpanan dan kunci AIT.",
                "Local prompt revisions could not be read. Check AIT storage and keys."));
        }
    }
}
