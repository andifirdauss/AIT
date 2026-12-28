using AIThread.Common.DTOs;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    public async Task<DiscoveryReport> ConfigureAsync(Guid id, DiscoveryConsent consent, CancellationToken ct)
    {
        if (consent.Enabled && !consent.Confirm) throw Consent;
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            if (!state.Entries.TryGetValue(id, out var root)) throw Consent;
            var preferences = new DiscoveryPreferences(consent.Enabled, consent.OnChange, consent.UseTeam);
            var changed = root.Preferences != preferences;
            if (changed)
            {
                if (_running.Remove(id, out var previous)) previous.Stop.Cancel();
                _failures.Remove(id);
                if (!preferences.Enabled || preferences.UseTeam != root.Preferences.UseTeam)
                    root.Reviews.RemoveAll(r => r.Advice != null);
                root.Preferences = preferences;
                await SaveAsync(state, ct);
                if (preferences.Enabled) Enqueue(id);
            }
            return await BuildAsync(state, root, null, ct);
        }
        finally { _gate.Release(); }
    }
}
