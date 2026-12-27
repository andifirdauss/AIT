using AIThread.Common.Localization;
using AIThread.Data.Memory;
using AIThread.Service.Discovery;
using AIThread.Service.Models;
using AIThread.Service.Security;

namespace AIThread.API.Infrastructure;

public static class ContractImpact
{
    public sealed record Selection(Guid[]? ProjectIds, string? Commit = null);
    public sealed record Choice(Guid? Id, string Name);
    public sealed record Change(string Kind, string Name, string Action, string File, int Line);
    public sealed record Reference(string File, int Line);
    public sealed record Proof(string Number, DateTime RunAt, string File, int Line);
    public sealed record Finding(int Change, string Status, List<Reference> References, Proof? Test);
    public sealed record Repository(Guid? Id, string Name, string Status, int Files, bool Partial, List<Finding> Findings);
    public sealed record Report(string? Commit, bool Partial, Change[] Changes, List<Repository> Repositories);

    internal static IEnumerable<Choice> Choices(ImpactScope scope) => scope.Linked.Select(p => new Choice(p.Id, p.Name))
        .Concat(scope.Unavailable.Select(name => new Choice(null, name)));

    private static SecretPolicy? Checkout(ImpactProject project, bool source = false)
    {
        try
        {
            var root = new DirectoryInfo(RepositoryFolders.Validate(project.Root));
            var policy = RepoSources.Policy(root);
            // A source checkout with every file deleted still has a meaningful diff against HEAD.
            return source || policy != null && root.EnumerateFileSystemInfos().Any(item => !item.Name.StartsWith('.')) ? policy : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal static async Task<Report> AnalyzeAsync(ImpactScope scope, Selection selection, LongMemoryStore store, CancellationToken ct)
    {
        var boundaries = RepoSources.Boundaries(scope.Boundaries);
        var policy = Checkout(scope.Source, source: true) ?? throw new AppValidationException(Lang.T(
            "Checkout proyek ini tidak tersedia atau tidak dapat dibaca.", "This project's checkout is unavailable or cannot be read."));
        ContractDiff.Result diff;
        try { diff = await ContractDiff.ReadAsync(scope.Source.Root, selection.Commit, policy, boundaries, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AppValidationException(Lang.T("Periksa akses ke file dan riwayat Git proyek ini.", "Check access to this project's files and Git history."));
        }
        var changes = diff.Changes.Select(c => new Change(c.Kind, c.Name, c.Action, c.File, c.Line)).ToArray();
        var repositories = new List<Repository>();
        var references = new ContractCode.References(diff.Changes);
        foreach (var target in scope.Linked.Where(p => selection.ProjectIds!.Contains(p.Id)))
        {
            ct.ThrowIfCancellationRequested();
            if (Checkout(target) is not { } targetPolicy)
            {
                repositories.Add(new(target.Id, target.Name, "unavailable", 0, false, []));
                continue;
            }
            if (changes.Length == 0) continue;
            var hits = new Dictionary<int, List<Reference>>();
            var truncated = false;
            var coverage = RepoSources.Scan(target.Id, target.Root, boundaries, (file, text) =>
            {
                foreach (var (index, line) in references.Find(file, text))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!hits.TryGetValue(index, out var sites)) hits[index] = sites = [];
                    if (sites.Count > 0 && sites[^1].File == file && sites[^1].Line == line) continue;
                    if (sites.Count == 8) { truncated = true; continue; }
                    sites.Add(new(file, line));
                }
                return true;
            }, ct, contracts: true);
            var (proofs, incomplete) = await ContractTests.FindAsync(store, target, targetPolicy, boundaries, diff, references, ct);
            var findings = new List<Finding>();
            foreach (var index in hits.Keys.Union(proofs.Keys).Order())
            {
                var test = proofs.GetValueOrDefault(index);
                findings.Add(new(index, test == null ? "code" : "verified", hits.GetValueOrDefault(index) ?? [], test));
            }
            repositories.Add(new(target.Id, target.Name, findings.Count == 0 ? "noMatch" : "detected", coverage.Files,
                coverage.Partial || incomplete || truncated, findings));
        }
        repositories.AddRange(scope.Unavailable.Select(name => new Repository(null, name, "unavailable", 0, false, [])));
        return new(diff.Commit, diff.Partial, changes, repositories);
    }
}
