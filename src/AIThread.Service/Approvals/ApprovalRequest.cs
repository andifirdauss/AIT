using System.Text;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Approvals;

// One action AIT wants to take: what kind, on what (see ApprovalKind) and a line saying what exactly happens.
// Pattern: for a command, the pattern "always allow the pattern" saves instead (ApprovalTargets.SuggestPattern).
public sealed record ApprovalItem(ApprovalKind Kind, string Target, string? Detail = null, string? Pattern = null);

// What AIT asks the developer before acting: the actions, why, and whether "allow always" may be offered (never for
// a push to a protected branch, nor for a target too long to save).
public sealed record ApprovalRequest(IReadOnlyList<ApprovalItem> Items, string Reason, bool AllowAlways = true)
{
    public bool AllowAlways { get; init; } = AllowAlways && Items.All(i => ApprovalTargets.CanSave(i.Kind, i.Target));

    // "Always allow the pattern" is offered: a command item has a pattern and "always" may be offered at all.
    public bool AllowPattern => AllowAlways && Items.Any(i => i.Pattern is not null);

    // "Always allow every command of the project" is offered: an item is a command (a long chain fits too, "*" is saved).
    public bool AllowAll => Items.Any(i => i.Kind == ApprovalKind.Command);

    public static string AllWarning => Lang.T(
        "Izinkan semua perintah di proyek ini, termasuk hapus, push, dan publish, tanpa bertanya lagi? File kredensial tetap dilindungi.",
        "Allow all commands in this project, including deletion, push and publish, without asking again? Credential files remain protected.");

    // A Prod database change: "rehearse locally first" is offered (and suggested).
    public bool AllowRehearse { get; init; }
    public bool AllowIndependent { get; init; }
    public string? SeparateBranch { get; init; }

    // Validate the same choices the card offers before consuming the pending request. Unknown enum values
    // must never reach a publisher, where even a non-denial would otherwise authorize the operation.
    public bool Offers(ApprovalDecision decision) => decision switch
    {
        ApprovalDecision.Once or ApprovalDecision.Deny => true,
        ApprovalDecision.Always => AllowAlways,
        ApprovalDecision.AlwaysPattern => AllowPattern,
        ApprovalDecision.AlwaysAll => AllowAll,
        ApprovalDecision.Rehearse => AllowRehearse,
        ApprovalDecision.WaitForTeam => Items.Any(i => i.Kind == ApprovalKind.TeamOverlap),
        ApprovalDecision.Independent => AllowIndependent,
        ApprovalDecision.SeparateBranch => SeparateBranch is not null,
        _ => false
    };

    // Shown to the developer (CLI, Telegram, the thread page) as the thread's reply.
    public string ToText()
    {
        var builder = new StringBuilder(Lang.T("**AIT minta izin**\n\n", "**AIT asks for permission**\n\n"));
        if (!string.IsNullOrWhiteSpace(Reason)) builder.Append(Reason.Trim()).Append("\n\n");
        foreach (var item in Items)
        {
            builder.Append("- **").Append(KindLabel(item.Kind)).Append("** `").Append(item.Target).Append('`');
            if (!string.IsNullOrWhiteSpace(item.Detail)) builder.Append(" — ").Append(item.Detail.Trim());
            builder.Append('\n');
        }

        // Keep reply codes inside unordered items: Markdown otherwise renumbers options when one is omitted.
        builder.Append('\n').Append(Lang.T("- **1. Izinkan sekali** — hanya untuk aksi ini\n", "- **1. Allow once** — for this action only\n"));
        if (Items.Any(i => i.Kind == ApprovalKind.TeamOverlap))
        {
            builder.Append(Lang.T("- **7. Tunggu tim** — cek lagi hingga dua menit\n", "- **7. Wait for the team** — recheck for up to two minutes\n"));
            if (AllowIndependent) builder.Append(Lang.T("- **8. Kerjakan bagian lain dulu** — minta keputusan lagi sebelum sisanya\n", "- **8. Do independent work first** — ask again before the rest\n"));
            if (SeparateBranch is { } branch) builder.Append(Lang.T($"- **9. Buat dan pindah ke branch `{branch}`** — lanjutkan di sana\n", $"- **9. Create and switch to branch `{branch}`** — continue there\n"));
        }
        if (AllowRehearse)
            builder.Append(Lang.T("- **6. Latihan lokal dulu** (disarankan) — tabel disalin ke SQLite di komputer ini dan perubahan dicoba di sana; AIT bertanya lagi sesudahnya\n",
                "- **6. Rehearse locally first** (suggested) — the table is copied to SQLite on this computer and the change is tried there; AIT asks again afterwards\n"));
        if (AllowAlways)
            builder.Append(Lang.T("- **2. Izinkan selalu** — disimpan di mesin ini untuk project ini (cabut di Project → Detail → Izin AIT)\n",
                "- **2. Always allow** — saved on this machine for this project (revoke in Project → Detail → AIT permissions)\n"));
        builder.Append(Lang.T("- **3. Tolak**\n", "- **3. Deny**\n"));
        if (AllowPattern)
        {
            var patterns = string.Join(", ", Items.Where(i => i.Pattern is not null).Select(i => $"`{i.Pattern}`").Distinct());
            builder.Append(Lang.T($"- **4. Izinkan selalu untuk pola** {patterns} — perintah lain yang diawali kata yang sama juga diizinkan\n",
                $"- **4. Always allow the pattern** {patterns} — other commands starting with the same words are allowed too\n"));
        }
        if (AllowAll)
            builder.Append(Lang.T("- **5. Izinkan semua perintah di project ini** — perlu konfirmasi terpisah, termasuk hapus/push/publish (file kredensial tetap ditolak)\n",
                "- **5. Allow all commands in this project** — requires separate confirmation, including delete/push/publish (credential files stay refused)\n"));
        builder.Append(Lang.T("\nBalas dengan nomor pilihan.", "\nReply with the option number."));
        return builder.ToString();
    }

    // For the buttons on the thread page; afterThread: a commit/push of a finished thread rather than a paused planner.
    public PendingApprovalDto ToDto(bool afterThread) =>
        new(Items.Select(i => new ApprovalItemDto(i.Kind, i.Target, i.Detail, i.Pattern)).ToList(), Reason, AllowAlways, ToText(), afterThread, AllowPattern, AllowAll, AllowRehearse, AllowIndependent, SeparateBranch);

    public static string KindLabel(ApprovalKind kind) => kind switch
    {
        ApprovalKind.WriteOutside => Lang.T("Ubah file di luar project", "Change files outside the project"),
        ApprovalKind.Command => Lang.T("Jalankan perintah", "Run a command"),
        ApprovalKind.Host => Lang.T("Akses host luar", "Call an outside host"),
        ApprovalKind.Commit => Lang.T("Commit", "Commit"),
        ApprovalKind.Push => Lang.T("Push", "Push"),
        ApprovalKind.Branch => Lang.T("Buat branch", "Create a branch"),
        ApprovalKind.PullRequest => Lang.T("Buka pull request", "Open a pull request"),
        ApprovalKind.DatabaseWrite => Lang.T("Ubah data database", "Change database rows"),
        ApprovalKind.TeamOverlap => Lang.T("Benturan pekerjaan tim", "Team work overlap"),
        _ => kind.ToString()
    };
}
