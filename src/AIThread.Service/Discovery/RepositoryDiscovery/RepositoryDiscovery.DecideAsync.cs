using AIThread.Service.Interfaces;
using AIThread.Service.Workspace;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task DecideAsync(State state, Entry source, IntegrationHint hint, DiscoveryAction request, IProjectService projects, CancellationToken ct)
    {
        var action = request.Action;
        if (action is not ("link" or "unlink" or "ignore" or "external" or "unavailable" or "remote" or "clone")) throw Consent;
        if ((action is "link" or "clone" or "unlink" || request.ShareTeam) && !request.Confirm) throw Consent;
        var previous = source.Choices.Find(c => Eq.Equals(c.Hint.Name, hint.Name));
        if (previous?.Target != null && action is not ("link" or "unlink" or "clone")) throw Consent;
        var remote = action is "remote" or "clone" ? RepositoryRemote.Normalize(request.Remote) ?? throw new AppValidationException(
            Lang.T("Gunakan alamat Git HTTPS tanpa kredensial.", "Use an HTTPS Git address without credentials.")) : previous?.Hint.Remote ?? hint.Remote;
        var choice = new Choice(hint with { Remote = remote }, action);
        if (action is "link" or "clone")
        {
            if (action == "clone" && (request.TargetId != null || request.Remote != remote || request.ShareTeam || request.ShareContext)) throw Consent;
            Entry target;
            if (request.TargetId is Guid id) target = state.Entries.GetValueOrDefault(id) ?? throw Consent;
            else
            {
                var path = request.Path ?? "";
                if (action == "clone")
                {
                    try { path = await RepositoryRemote.CloneAsync(remote!, path, ct); }
                    catch (InvalidOperationException ex) { throw new AppValidationException(ex.Message); }
                }
                var root = RepositoryFolders.Validate(path);
                if (AIThread.Service.Security.SecretPaths.IsProtected(root, null, null) || ProjectLocator.Inspect(root) is null) throw new AppValidationException(Lang.T(
                    "Pilih akar repositori atau folder dengan manifest proyek.", "Choose the repository root or a project manifest folder."));
                var registered = await projects.RegisterAsync(root, ct);
                if (!Eq.Equals(registered.RootPath, root)) throw Consent;
                if (!state.Entries.TryGetValue(registered.Id, out target!) || target.Owner.Key != registered.Key)
                    state.Entries[registered.Id] = target = new Entry(new(registered.Id, registered.Key, registered.Name, root));
            }
            var node = target.Owner;
            if (node.Id == source.Owner.Id || Eq.Equals(node.Root, source.Owner.Root) || Eq.Equals(node.Key, source.Owner.Key)) throw Consent;
            var checkedRoot = RepositoryFolders.Validate(node.Root);
            if (target.Profile is null || target.Dirty) Scan(target, ct);
            var origin = RepositoryRemote.Local(checkedRoot);
            if (remote != null && origin != null && !Eq.Equals(ProjectKeyResolver.NormalizeRemoteUrl(remote), ProjectKeyResolver.NormalizeRemoteUrl(origin)))
                throw new AppValidationException(Lang.T("Alamat Git berbeda dari origin folder. Periksa pilihan Anda.", "Git address differs from the folder origin. Check your selection."));
            var profile = target.Profile!;
            var shared = source.Team.FirstOrDefault(x => Eq.Equals(x.Name, hint.Name));
            if (request.ShareTeam)
            {
                if (!store.IsExternal || ProjectKeyResolver.IsLocal(source.Owner.Key) || ProjectKeyResolver.IsLocal(node.Key))
                    throw new AppValidationException(Lang.T("Gunakan penyimpanan bersama dan kunci nonlokal untuk kedua proyek.", "Use shared storage and non-local keys for both projects."));
                if (shared != null && shared.TargetKey != node.Key) throw new AppValidationException(Lang.T(
                    "Relasi tim berbeda. Tinjau dan lepaskan relasi tim lama dahulu.", "The team link differs. Review and unlink the old team mapping first."));
                var matches = hint.Contracts.Intersect(profile.Contracts, Eq).ToArray();
                var link = new TeamIntegration(source.Owner.Key, node.Key, hint.Name, origin ?? remote,
                    hint.Contracts, profile.Modules.Take(40).ToArray(), matches.Length > 0 ? "matched" : "confirmed");
                await registry.SaveAsync(link, ct);
            }
            choice = new(hint with { Remote = origin ?? remote }, "linked", node.Id, node.Key, node.Root, request.ShareContext, StoreKey());
        }
        else if (action == "unlink" && request.ShareTeam)
        {
            if (!store.IsExternal) throw Consent;
            await registry.RemoveAsync(source.Owner.Key, hint.Name, ct);
        }
        if (previous != null) source.Choices.Remove(previous);
        if (action != "unlink") source.Choices.Add(choice);
    }
}
