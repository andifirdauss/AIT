using AIThread.Common.DTOs;
using AIThread.Common.Localization;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private async Task<string> BuildContextAsync(Session session, CancellationToken ct)
    {
        var options = session.State.Options;
        var desktopLimit = options.DesktopBudgetTokens * 4;
        var policy = Security.SecretPolicy.Load(session.Project.RootPath);
        var text = await ReadAsync(session, "ait_get_context", null, ct, options.Files ? Math.Max(desktopLimit, options.FileBudgetChars) : desktopLimit, policy);
        var now = clock.GetUtcNow().UtcDateTime;
        _prepared[session.Project.Id] = new PreparedContext(now, Clip(text, desktopLimit), Lang.Current, policy);
        session.State.LastPreparedAt = now;
        var activities = session.State.Activities;
        var message = Lang.T("Konteks proyek disiapkan.", "Project context prepared.");
        if (activities.LastOrDefault() is { Kind: HubActivityKind.Refresh } last && last.Text == message)
            activities[^1] = last with { At = now };
        else Activity(session, HubActivityKind.Refresh, "AIT", message);
        if (!options.Files) return text;
        var export = Clip(text, options.FileBudgetChars);
        // HubFiles rejects files over 128 KiB, including its own previous exports.
        const int maxBytes = 128 * 1024;
        if (export.Length > maxBytes / 3 && System.Text.Encoding.UTF8.GetByteCount(export) > maxBytes)
            export = Clip(export, maxBytes / 3);
        return export;
    }
}
