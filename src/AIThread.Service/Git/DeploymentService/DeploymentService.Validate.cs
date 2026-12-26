using System.Globalization;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Diagnostics;
using AIThread.Service.Models;

namespace AIThread.Service.Git;

public sealed partial class DeploymentService
{
    private DeploymentEvent Validate(ReportDeploymentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Environment) || request.Environment.Length > ProjectEnvironment.MaxNameLength ||
            request.Ref is { Length: > ProjectEnvironment.MaxRefLength })
            throw new AppValidationException(Lang.T("Gunakan nama environment terdaftar dan ref yang valid.", "Use a registered environment name and a valid ref."));
        if (request.Commit is not { Length: 40 or 64 } sha || !sha.All(char.IsAsciiHexDigit) || sha.All(c => c == '0'))
            throw new AppValidationException(Lang.T("Kirim SHA commit lengkap (40 atau 64 digit heksadesimal).", "Send the full commit SHA (40 or 64 hex digits)."));
        if (request.Status is not (Deployed or Failed or RolledBack))
            throw new AppValidationException(Lang.T("Status harus deployed, failed, atau rolled_back.", "Status must be deployed, failed, or rolled_back."));
        if (request.OccurredAt is not { Length: <= 33 } time ||
            !DateTime.TryParseExact(time, ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss'+00:00'",
                "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'+00:00'"],
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var occurred) ||
            occurred < DateTime.UnixEpoch || occurred > DateTime.UtcNow.AddMinutes(5))
            throw new AppValidationException(Lang.T("Gunakan waktu event ISO 8601 UTC (Z atau +00:00), maksimal 5 menit di masa depan.",
                "Use an ISO 8601 UTC event time (Z or +00:00), at most 5 minutes in the future."));
        if (request.Note is { Length: > 500 })
            throw new AppValidationException(Lang.T("Catatan maksimal 500 karakter.", "Note must be at most 500 characters."));
        string? note = null;
        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            var masked = secrets.Redact(DiagnosticText.Mask(Credentials().Replace(request.Note.Trim(), "[secret]")));
            note = masked.Length > 500 ? masked[..500] : masked;
        }
        return new DeploymentEvent
        {
            EventKey = Metadata(request.EventId, 120), Commit = sha.ToLowerInvariant(), Version = Metadata(request.Version, 120),
            Status = request.Status, Source = Metadata(request.Source, 80, allowSpace: true), Note = note,
            // External providers can store timestamps to microsecond precision. Make subsequent retries comparable.
            OccurredAt = occurred.AddTicks(-(occurred.Ticks % 10))
        };
    }
}
