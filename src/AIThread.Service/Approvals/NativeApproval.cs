using System.Text;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;

namespace AIThread.Service.Approvals;

// Indices in a picker are not ApprovalDecision values. The server retains this mapping for one prompt only.
internal static class NativeApproval
{
    internal static NativeChoicePrompt? Create(ApprovalRequest request, NativeChoiceClient client, string project,
        Func<string, string> mask, bool advanced = false)
    {
        var options = new List<QuestionOption>();
        var decisions = new List<ApprovalDecision?>();
        void Add(ApprovalDecision? decision, string label, string? detail = null)
        {
            if (decision is { } value && !request.Offers(value)) return;
            options.Add(new(label, detail));
            decisions.Add(decision);
        }

        var title = new StringBuilder();
        var team = request.Offers(ApprovalDecision.WaitForTeam);
        if (advanced)
        {
            if (!request.AllowAll) return null;
            title.AppendLine(ApprovalRequest.AllWarning);
            Add(ApprovalDecision.Deny, Lang.T("Tolak", "Deny"));
            if (request.AllowPattern)
            {
                var patterns = string.Join(", ", request.Items.Select(i => i.Pattern).OfType<string>().Distinct());
                title.AppendLine(Lang.T($"Pola: {patterns}", $"Pattern: {patterns}"));
                Add(ApprovalDecision.AlwaysPattern, Lang.T("Izinkan hanya pola ini", "Always allow this pattern only"), patterns);
            }
            Add(ApprovalDecision.AlwaysAll, Lang.T("Ya, izinkan semua perintah", "Yes, allow all commands"),
                Lang.T("Berlaku untuk proyek ini di mesin ini", "For this project on this machine"));
        }
        else
        {
            Add(ApprovalDecision.Rehearse, Lang.T("Latihan lokal dulu", "Rehearse locally first"), Lang.T("Salinan SQLite, lalu tanya lagi", "SQLite copy, then ask again"));
            Add(ApprovalDecision.WaitForTeam, Lang.T("Tunggu tim", "Wait for the team"));
            Add(ApprovalDecision.Once, team ? Lang.T("Tetap lanjut", "Continue anyway") : Lang.T("Izinkan sekali", "Allow once"));
            Add(ApprovalDecision.Always, Lang.T("Izinkan selalu", "Always allow"), Lang.T("Hanya target ini, untuk proyek ini", "These targets only, for this project"));
            Add(ApprovalDecision.Deny, Lang.T("Tolak", "Deny"));
            Add(ApprovalDecision.Independent, Lang.T("Kerjakan bagian lain dulu", "Do independent work first"));
            if (request.SeparateBranch is { } branch)
                Add(ApprovalDecision.SeparateBranch, Lang.T($"Pindah ke branch baru {branch}", $"Switch to new branch {branch}"));
            if (request.AllowAll) Add(null, Lang.T("Opsi lanjutan…", "Advanced options…"),
                request.AllowPattern ? Lang.T("Pola atau semua perintah", "Pattern or all commands") : Lang.T("Semua perintah proyek", "All project commands"));
        }

        title.Append("AIT · ").AppendLine(project);
        foreach (var item in request.Items)
        {
            title.Append(ApprovalRequest.KindLabel(item.Kind)).Append(": ").Append(item.Target);
            if (!string.IsNullOrWhiteSpace(item.Detail)) title.Append(" · ").Append(item.Detail);
            title.AppendLine();
        }
        if (!advanced) title.Append(request.Reason.Trim());
        var text = mask(title.ToString().Trim());
        // Never turn a truncated action into a permission. Use the full text card on an unsupported turn.
        if (text.Length > 4096 || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ||
            options.Any(o => o.Label.Length > 120 || o.Description?.Length > 512)) return null;
        return new NativeChoicePrompt($"toolu_ait_{Guid.NewGuid():N}", client, Lang.Current, text, options)
        {
            Decisions = decisions, Project = project
        };
    }
}
