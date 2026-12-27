using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Memory;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryStorageService
{
    private async Task<MemoryConflictDto?> ReviewConflictAsync(MemoryLevel level, string key, ResolveMemoryConflictRequest? request, CancellationToken ct)
    {
        // Provider changes use the same lock. A stale preview cannot target a different server, even
        // when both servers contain a conflict at the same id with exactly the same contents.
        await _updateLock.WaitAsync(ct);
        try
        {
            string Mask(string value)
            {
                if (shortStore.Connection.Password is { Length: > 0 } shortPassword) value = value.Replace(shortPassword, "[redacted]", StringComparison.Ordinal);
                if (longStore.Connection.Password is { Length: > 0 } longPassword) value = value.Replace(longPassword, "[redacted]", StringComparison.Ordinal);
                if (businessStore.Connection.Password is { Length: > 0 } businessPassword) value = value.Replace(businessPassword, "[redacted]", StringComparison.Ordinal);
                return secrets.Redact(value);
            }
            MemoryConflictRowDto Redact(MemoryConflictRowDto row) => row with
            {
                Label = Mask(row.Label),
                Description = row.Description is null ? null : Mask(row.Description),
                Fields = row.Fields.ToDictionary(p => p.Key, p => Mask(p.Value))
            };
            if (request?.Description is { } text && text != Mask(text))
                throw new AppValidationException(Lang.T("Hapus secret dari isi gabungan.", "Remove secrets from the merged content."));
            var preview = level switch
            {
                MemoryLevel.Short => await shortStore.ReviewConflictAsync(key, request, ct),
                MemoryLevel.Long => await longStore.ReviewConflictAsync(key, request, ct),
                _ => throw new AppValidationException(Lang.T("Level memory tidak valid.", "Invalid memory level."))
            };
            return preview is null || request is not null ? preview : preview with
            {
                Local = preview.Local.Select(Redact).ToArray(),
                Server = preview.Server.Select(Redact).ToArray()
            };
        }
        catch (MemoryConflictValidationException ex) { throw new AppValidationException(ex.Message); }
        finally { _updateLock.Release(); }
    }
}
