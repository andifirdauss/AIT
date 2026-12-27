using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    // Baca berkas utuh agar komentar atau atribut akses di awal tidak terpotong.
    private async Task<bool> IndexTechnicalAsync(RepoProject project, Snapshot snapshot, IReadOnlyList<SourceFile> files,
        WorkspaceScope scope, CancellationToken ct)
    {
        if (policies?.Get(project.Id).Mode is not ("balanced" or "automatic")) return false;
        var cached = await TechnicalMemory.CachedAsync(project.Id, project.Key, scope, snapshot.Ref, _stateDirectory, ct);
        var facts = new List<TechnicalFact>();
        var blobs = new Dictionary<string, string>();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (facts.Count >= 8_000) break;
            if (Path.GetExtension(file.Path).ToLowerInvariant() is not (".cs" or ".ts" or ".tsx" or ".js" or ".mjs" or ".cjs" or ".jsx")
                || secrets.Redact(file.Path) != file.Path || TechnicalMemory.IsSensitive(file.Path)) continue;
            IReadOnlyList<TechnicalFact> extracted;
            if (cached.TryGetValue(file.Path, out var old) && old.Blob == file.Blob) extracted = old.Facts;
            else
            {
                var blob = await ReadGitAsync(project.RootPath, ["cat-file", "blob", file.Blob], ct);
                if (!blob.Ok) throw new AppValidationException(LocalCheckoutRequired);
                if (blob.Output.Contains('\0')) continue;
                var safe = secrets.RedactFile(Path.Combine(scope.Root, file.Path), blob.Output, scope.Secrets.Keys);
                extracted = TechnicalMemory.Extract(file.Path, safe, 1);
            }
            if (extracted.Count == 0) continue;
            blobs.Add(file.Path, file.Blob);
            facts.AddRange(extracted.Take(8_000 - facts.Count));
        }
        if (policies.Get(project.Id).Mode is not ("balanced" or "automatic") || await GetProjectAsync(project.Id, ct) != project)
            throw DraftChanged;
        TechnicalMemory.Replace(project.Id, project.Key, scope.Root, snapshot.Ref, snapshot.Commit, facts, _stateDirectory, scope.Secrets, blobs);
        return true;
    }
}
