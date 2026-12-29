using AIThread.Service.Workspace;
using AIThread.Service.Workspace.Structure;

namespace AIThread.Service.Orchestration;

public sealed partial class CodeSkeletonTools
{
    private static OutlinedFile? Read(WorkspaceScope scope, string full)
    {
        var language = OutlineLanguages.Of(full);
        if (language is null || scope.IsProtected(full) || Security.SecretPaths.IsProtected(full, scope.Root, Security.SecretPolicy.Load(scope.Root)) ||
            new FileInfo(full).Length > CodeStructureScanner.MaxParseBytes) return null;
        // The same reading as the call scanner, so body hashes compare.
        var content = File.ReadAllText(full);
        var outline = scope.PreparedOutlines is { } prepared && prepared.TryGetValue(full, out var known) && known.Hash == StructureFile.Stamp(content)
            ? known.Outline : OutlineLanguages.Outline(language, content);
        return new OutlinedFile(language, WorkspaceTools.SplitLines(content).Select(l => l.TrimEnd('\r')).ToArray(), outline);
    }
}
