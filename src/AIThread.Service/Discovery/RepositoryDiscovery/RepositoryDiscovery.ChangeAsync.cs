using AIThread.Service.Interfaces;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    public async Task<DiscoveryReport> ChangeAsync(Guid id, DiscoveryAction request, IProjectService? projects, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            if (!state.Entries.TryGetValue(id, out var root)) throw new AppValidationException(Lang.T("Proyek tidak ditemukan.", "Project not found."));
            string? once = null;
            if (request.Action is "scan" or "view")
            {
                var sources = Graph(state, id).Select(x => x.Source).Where(source => Directory.Exists(source.Owner.Root) &&
                    (request.Action == "scan" || source.Profile?.UnresolvedHttp is null)).ToArray();
                if (sources.Length != 0)
                {
                    foreach (var source in sources) source.Dirty = true;
                    await SaveAsync(state, ct);
                    foreach (var source in sources)
                    {
                        Scan(source, ct);
                        await SaveAsync(state, ct);
                    }
                }
            }
            switch (request.Action)
            {
                case "view": case "scan": break;
                case "reject":
                    if (!request.Confirm || !root.Preferences.Enabled || _running.ContainsKey(id)) throw Consent;
                    var report = await BuildAsync(state, root, null, ct);
                    var rejected = report.Links.FirstOrDefault(x => x.SourceId == request.SourceId && Eq.Equals(x.Hint.Name, request.Name));
                    if (rejected?.Advice is not { } advice || advice.Fingerprint != request.Fingerprint) throw Stale;
                    var index = root.Reviews.FindIndex(r => r.Advice == advice);
                    root.Reviews[index] = root.Reviews[index] with { Advice = null };
                    break;
                case "later":
                    foreach (var (entry, _, _) in Graph(state, id)) entry.SnoozeUntil = DateTime.UtcNow.AddHours(8);
                    break;
                case "forget": state.Workspaces.RemoveAll(w => Eq.Equals(w, request.Path)); break;
                case "workspace": case "search":
                    if (!request.Confirm) throw Consent;
                    var folder = RepositoryFolders.Validate(request.Path ?? "");
                    if (AIThread.Service.Security.SecretPaths.IsProtected(folder, null, null)) throw Consent;
                    if (request.Action == "workspace")
                    {
                        if (!state.Workspaces.Contains(folder, Eq)) state.Workspaces.Add(folder);
                    }
                    else if (Eq.Equals(folder, Path.GetDirectoryName(root.Owner.Root)) || state.Workspaces.Contains(folder, Eq)) once = folder;
                    else throw Consent;
                    break;
                default:
                    var source = Graph(state, id).Select(x => x.Source).FirstOrDefault(e => e.Owner.Id == request.SourceId);
                    if (source is null || projects is null) throw Consent;
                    if (request.Fingerprint != null)
                    {
                        if (!request.Confirm) throw Consent;
                        var selected = await ValidateSelectionAsync(state, root, request, ct);
                        if (selected.Category != request.Action || selected.TargetId != request.TargetId && request.Action == "link") throw Consent;
                    }
                    if (root.Preferences.UseTeam || request.ShareTeam) await TeamAsync(source, ct);
                    var hint = Hints(source).FirstOrDefault(h => Eq.Equals(h.Name, request.Name)) ?? throw Consent;
                    await DecideAsync(state, source, hint, request, projects, ct);
                    foreach (var owner in state.Entries.Values)
                        owner.Reviews.RemoveAll(r => r.SourceId == source.Owner.Id && Eq.Equals(r.Name, hint.Name));
                    break;
            }
            if (request.Action is not ("view" or "scan" or "search")) await SaveAsync(state, ct);
            if (request.Action is "workspace" or "forget")
            {
                foreach (var owner in state.Entries.Values.Where(e => e.Preferences is { Enabled: true, OnChange: true }))
                    Enqueue(owner.Owner.Id, rescan: false);
            }
            else if (request.Action is "scan" or "link" or "clone" or "unlink") ScheduleAffected(state, id);
            return await BuildAsync(state, root, once, ct);
        }
        catch (InvalidOperationException ex) when (ex.GetType() == typeof(InvalidOperationException))
        {
            throw new AppValidationException(Lang.T("Periksa folder, URL Git, izin dan kunci proyek bersama.", "Check the folder, Git URL, access and shared project keys."));
        }
        finally { _gate.Release(); }
    }

    private static AppValidationException Consent => new(Lang.T("Periksa pilihan dan konfirmasi izin untuk proyek ini.", "Check the selection and confirm permission for this project."));
}
