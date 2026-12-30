using System.Text.RegularExpressions;
using AIThread.Common.Chat;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

internal enum RecoveryAction { Retry, Continue, Backup, Keep }

// Only short, standalone commands. Never interpret a numbered answer to a permission request as recovery.
public static partial class RetryReply
{
    public static bool IsMatch(string? reply) => Parse(reply) is RecoveryAction.Retry or RecoveryAction.Continue or RecoveryAction.Backup;

    internal static RecoveryAction? Parse(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return null;
        if (Pattern().IsMatch(reply)) return RecoveryAction.Retry;
        return reply.Trim().TrimEnd('.', '!').TrimEnd().ToLowerInvariant() switch
        {
            "lanjutkan sisa" or "lanjutkan tugas tersisa" or "continue remaining" or "continue remaining tasks" => RecoveryAction.Continue,
            "ulangi cadangan" or "retry backup" => RecoveryAction.Backup,
            "berhenti simpan" or "stop keep" => RecoveryAction.Keep,
            _ => null
        };
    }

    internal static string Interruption(ThreadSource source, string? session, string? json, IReadOnlyCollection<string> done)
    {
        if (!RecoveryCheckpoint.Available(json) || !ThreadPlan.TryParse(json!, out var plan, out _) || plan is null) return string.Empty;
        var remaining = plan.Tasks.Count(t => t is not null && !done.Contains(t.Id, StringComparer.OrdinalIgnoreCase));
        if (remaining == 0) return string.Empty;
        var total = plan.Tasks.Count;
        var choices = source == ThreadSource.ClaudeCode || ChatSessionKey.IsValid(session) ? Hint(remaining)
            : Lang.T("Pilih Ulangi yang gagal di halaman thread untuk melanjutkan. Perubahan tersimpan kecuali Anda memilih Rollback.",
                "Choose Retry failed tasks on the thread page to continue. Changes are kept unless you choose Rollback.");
        return Lang.T($"\n\n{total - remaining}/{total} tugas berhasil. ", $"\n\n{total - remaining}/{total} tasks succeeded. ") + choices;
    }

    internal static string Hint(int remaining) => Lang.T(
        $"Balas `ulangi` untuk melanjutkan {remaining} tugas tersisa (disarankan), `ulangi cadangan` untuk memakai Executor cadangan jika diatur, atau `berhenti simpan` untuk mempertahankan perubahan. Untuk membatalkan perubahan, pilih Rollback di halaman thread.",
        $"Reply `retry` to continue {remaining} remaining {(remaining == 1 ? "task" : "tasks")} (recommended), `retry backup` to use a configured backup Executor, or `stop keep` to keep the changes. To undo changes, choose Rollback on the thread page.");

    internal static string Unavailable => Lang.T("Tidak ada tugas tertunda yang bisa dipulihkan di sesi ini. Periksa halaman thread.",
        "No unfinished tasks can be recovered in this session. Check the thread page.");

    [GeneratedRegex(@"^\s*(?:ulangi|ulang|coba\s+(?:lagi|ulang)|retry|try\s+again)(?:\s+(?:tugas\s+)?yang\s+gagal|\s+(?:the\s+)?failed(?:\s+tasks?)?)?\s*[.!]*\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();
}
