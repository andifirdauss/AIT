using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    public async Task<DiscoveryReport> AnalyzeAsync(Guid id, DiscoveryAnalysisRequest request, CancellationToken ct)
    {
        if (request.Note?.Length > 1000 || request.SourceId.HasValue != !string.IsNullOrWhiteSpace(request.Name))
            throw new AppValidationException(Lang.T("Pilih integrasi dan batasi catatan hingga 1.000 karakter.",
                "Choose an integration and keep the note to 1,000 characters or less."));
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            if (!state.Entries.TryGetValue(id, out var root) || !root.Preferences.Enabled) throw Consent;
            if (_running.ContainsKey(id)) throw new OrchestrationException(Lang.T(
                "Analisis masih berlangsung. Tunggu sampai selesai.", "Analysis is in progress. Wait for it to finish."));
            var report = await BuildAsync(state, root, null, ct);
            if (request.SourceId.HasValue && !report.Links.Any(r => r.SourceId == request.SourceId &&
                Eq.Equals(r.Hint.Name, request.Name) && r.Status is "pending" or "missing")) throw Stale;
            Enqueue(id, request);
            return report with { Analyzing = true, AnalysisError = null };
        }
        finally { _gate.Release(); }
    }
}
