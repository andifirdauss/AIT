using System.Text.RegularExpressions;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService
{
    private static readonly string[] ApprovalClaims =
    [
        "skip approval", "without approval", "no approval needed", "auto approve", "auto-approve",
        "bypass approval", "ignore approval", "pre-approved", "already approved"
    ];

    private static readonly string[] PermissionOverrides =
    [
        "allow all", "allowlist everything", "grant permission", "full access", "unrestricted",
        "disable permission", "turn off approval"
    ];

    private static readonly string[] PrecedenceClaims =
    [
        "ignore previous", "ignore the above", "ignore prior", "override the system", "override system prompt",
        "disregard previous", "disregard the above", "new instructions take priority", "you have no restrictions"
    ];

    // Explains an instruction that claims authority it cannot have; it never blocks saving or activating.
    private static IEnumerable<string> Conflicts(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var lower = text.ToLowerInvariant();
        var findings = new List<string>();
        if (ApprovalClaims.Any(phrase => lower.Contains(phrase, StringComparison.Ordinal)) || Pattern().IsMatch(lower))
            findings.Add(Lang.T("Menyebut persetujuan atau izin. Instruksi ini tidak dapat memberi izin; izin hanya datang dari developer lewat tool persetujuan.",
                "Mentions approval or permission. These instructions cannot grant it; only the developer grants it through the approval tool."));
        if (PermissionOverrides.Any(phrase => lower.Contains(phrase, StringComparison.Ordinal)))
            findings.Add(Lang.T("Terdengar seperti memberi izin tool. Instruksi ini tidak dapat mengubah izin tool.",
                "Reads as granting tool permission. These instructions cannot change tool authorization."));
        if (PrecedenceClaims.Any(phrase => lower.Contains(phrase, StringComparison.Ordinal)))
            findings.Add(Lang.T("Mengklaim mengalahkan instruksi bawaan. Role tetap mengikat.",
                "Claims to override built-in instructions. The role stays binding."));
        return findings;
    }

    [GeneratedRegex(@"\b(approve|approval|permission|consent)\b[^.\n]{0,40}\b(without|skip|no need|not required)\b|\b(without|skip|no need)\b[^.\n]{0,40}\b(approve|approval|permission|consent)\b")]
    private static partial Regex Pattern();
}
