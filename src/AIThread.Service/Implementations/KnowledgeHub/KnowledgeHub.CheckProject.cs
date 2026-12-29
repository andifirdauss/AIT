using AIThread.Common.Localization;
using AIThread.Service.Desktop;
using AIThread.Service.Models;
using AIThread.Service.Security;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static void CheckProject(Session session)
    {
        var root = session.Project.RootPath;
        try { DesktopStore.CheckPath(root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new AppValidationException(Lang.T("Folder proyek lokal tidak tersedia atau tidak aman.", "The local project folder is unavailable or unsafe."));
        }
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(full) || string.IsNullOrWhiteSpace(session.Project.ProjectKey) || SecretPaths.IsProtected(full, null, null)
            || ProjectLocator.IsBlockedRoot(full))
            throw new AppValidationException(Lang.T("Folder proyek lokal tidak tersedia atau tidak aman.", "The local project folder is unavailable or unsafe."));
    }
}
