using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private static void Scan(Entry entry, CancellationToken ct)
    {
        var root = RepositoryFolders.Validate(entry.Owner.Root);
        if (AIThread.Service.Security.SecretPaths.IsProtected(root, null, null)) throw Consent;
        var profile = IntegrationDetector.Read(root, ct);
        entry.Profile = profile;
        entry.Dirty = false;
    }
}
