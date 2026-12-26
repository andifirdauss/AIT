using AIThread.Common.Localization;
using AIThread.Service.Diagnostics;
using AIThread.Service.Models;

namespace AIThread.Service.Git;

public sealed partial class DeploymentService
{
    // Keys must stay distinct. Reject sensitive metadata instead of storing two keys under the same mask.
    private string Metadata(string? value, int limit, bool allowSpace = false)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit || value != value.Trim() ||
            !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':' or '/' or '+' or '@' || (allowSpace && c == ' ')) ||
            Credentials().IsMatch(value) || DiagnosticText.Mask(value) != value || secrets.Redact(value) != value)
            throw new AppValidationException(Lang.T(
                "eventId dan version (maks. 120), source (maks. 80): gunakan huruf ASCII, angka atau ._-:/+@ tanpa secret. Spasi hanya untuk source.",
                "eventId and version (max 120), source (max 80): use ASCII letters, digits or ._-:/+@ without secrets. Spaces only in source."));
        return value;
    }
}
