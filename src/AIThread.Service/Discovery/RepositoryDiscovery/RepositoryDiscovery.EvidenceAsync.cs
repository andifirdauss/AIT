using System.Text.RegularExpressions;
using AIThread.Common.DTOs;
using AIThread.Service.Security;
using AIThread.Service.Workspace;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    public async Task<DiscoveryExcerpt> EvidenceAsync(Guid id, Guid sourceId, string name, string fingerprint, int index, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            if (!state.Entries.TryGetValue(id, out var root) || !root.Preferences.Enabled) throw Consent;
            var report = await BuildAsync(state, root, null, ct);
            var row = report.Links.SingleOrDefault(x => x.SourceId == sourceId && Eq.Equals(x.Hint.Name, name));
            if (row?.Advice is not { } advice || advice.Fingerprint != fingerprint || (uint)index >= advice.Evidence.Length) throw Stale;
            var evidence = advice.Evidence[index];
            if (evidence.Line < 1 || !state.Entries.TryGetValue(evidence.ProjectId, out var entry)) throw Stale;
            if (entry.Owner.Id != sourceId && !row.Candidates.Any(c => c.ProjectId == entry.Owner.Id)) throw Consent;

            // Re-establish provenance from the current checkout. The request cannot supply a path or line.
            Scan(entry, ct);
            var sites = entry.Owner.Id == sourceId
                ? entry.Profile!.Hints.FirstOrDefault(h => Eq.Equals(h.Name, name))?.Sites : entry.Profile!.Providers;
            if (sites == null || !sites.Contains(new IntegrationSite(evidence.Path, evidence.Line, evidence.Kind, evidence.Contract))) throw Stale;
            var scope = new WorkspaceScope(entry.Owner.Root);
            if (Path.IsPathRooted(evidence.Path) || !scope.TryResolve(evidence.Path, out var full, out _) || scope.IsIgnoredPath(evidence.Path)) throw Consent;
            for (var path = full; !Eq.Equals(path, scope.Root); path = Path.GetDirectoryName(path)!)
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw Consent;
            await using var stream = File.OpenRead(full);
            if (stream.Length > 512 * 1024) throw Stale;
            using var reader = new StreamReader(stream);
            string? line = null;
            for (var n = 0; n < evidence.Line; n++) line = await reader.ReadLineAsync(ct) ?? throw Stale;
            // Do not return adjacent lines, literal URLs, environment/config values or code comments to the browser.
            var text = line!;
            if (SecretRules.IsConfigFile(full) || Path.GetExtension(full).ToLowerInvariant() is ".json" or ".gitmodules" or ".csproj" or ".props" or ".vbproj" or ".fsproj" ||
                evidence.Kind is "config" or "ci" or "submodule" or "compose")
                text = $"{name} · {evidence.Contract ?? evidence.Kind}";
            else
            {
                text = SecretRules.Redact(text, true, scope.Secrets.Keys, static (_, _) => "[redacted]");
                text = Regex.Replace(text, """([\"'`])(?:\\.|(?!\1).)*?(?:\1|$)|//.*|/\*.*|#.*""", "…",
                    RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                if (evidence.Contract != null) text += "  ·  " + evidence.Contract;
            }
            return new(evidence.Path, evidence.Line, evidence.Line, [text[..Math.Min(text.Length, 500)]]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or RegexMatchTimeoutException)
        { throw Stale; }
        finally { _gate.Release(); }
    }
}
