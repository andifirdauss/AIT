using System.Text.RegularExpressions;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Security;
using AIThread.Service.Workspace;

namespace AIThread.API.Infrastructure;

// Compare declarations, not added patch lines. Full pre/post images preserve attributes, signatures, and deleted contracts.
internal static class ContractDiff
{
    private const int FileLimit = 64;
    private const int ByteLimit = 12 * 1024 * 1024;
    internal sealed record Change(string Kind, string Name, string Action, string File, int Line, DateTime? Since);
    internal sealed record Result(string? Commit, List<Change> Changes, bool Partial);
    private sealed record Pair(string File, string? Before, string? After, bool Deleted = false);
    internal static bool ValidRevision(string? value) => value is null or "HEAD" || value.Length is >= 7 and <= 64 && value.All(char.IsAsciiHexDigit);
    private static AppValidationException Unavailable => new(Lang.T(
        "Riwayat Git lokal tidak tersedia. Periksa checkout, commit, dan induknya.",
        "Local Git history unavailable. Check the checkout, commit and its parent."));

    internal static async Task<Result> ReadAsync(string root, string? revision, SecretPolicy policy, HashSet<string> boundaries, CancellationToken ct)
    {
        Task<GitResult> Git(string[] args, string? input = null) => GitProcess.RunAsync(root,
            ["--no-replace-objects", "--literal-pathspecs", "-c", "core.fsmonitor=false", .. args], ct, input,
            timeout: TimeSpan.FromSeconds(8), localOnly: true);
        var repo = await Git(["rev-parse", "--is-inside-work-tree"]);
        if (!repo.Ok || repo.Output.Trim() != "true") throw Unavailable;
        var head = await Git(["rev-parse", "--verify", "--quiet", "--end-of-options", (revision ?? "HEAD") + "^{commit}"]);
        var tip = head.Output.Trim();
        string? commit = null;
        DateTime? committed = null;
        var partial = false;
        var pairs = new Dictionary<string, Pair>(StringComparer.Ordinal);
        void Add(Pair pair)
        {
            if (!RepoSources.ContractFile(pair.File)) return;
            if (pairs.Count == FileLimit) { partial = true; return; }
            try
            {
                if (RepoSources.Allowed(root, pair.File, policy, boundaries)) pairs.TryAdd(pair.File, pair);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { partial = true; }
        }
        if (head.Ok)
        {
            string[] options = ["--raw", "--no-abbrev", "--no-ext-diff", "--no-textconv", "--no-renames", "--relative", "--ignore-submodules=all", "-z"];
            GitResult diff;
            if (revision == null)
                diff = await Git(["diff-index", .. options, tip, "--", "."]);
            else
            {
                commit = tip;
                var metadata = await Git(["show", "--no-patch", "--format=%ct %P", tip, "--"]);
                var fields = metadata.Output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (!metadata.Ok || fields.Length == 0 || !long.TryParse(fields[0], out var seconds)
                    || seconds is < -62135596800 or > 253402300799) throw Unavailable;
                committed = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
                // A shallow boundary is not an initial commit. Never report its entire tree as added.
                if (fields.Length == 1 && (await Git(["rev-parse", "--is-shallow-repository"])).Output.Trim() == "true") throw Unavailable;
                string[] range = fields.Length == 1 ? ["--root", tip] : [fields[1], tip];
                diff = await Git(["diff-tree", "-r", "--no-commit-id", .. options, .. range, "--", "."]);
            }
            if (!diff.Ok) throw Unavailable;
            var entries = GitProcess.Entries(diff.Output);
            for (var i = 0; i < entries.Count; i += 2)
            {
                ct.ThrowIfCancellationRequested();
                var fields = entries[i].Split(' ');
                if (i + 1 == entries.Count || fields.Length != 5 || fields[4] is not ("A" or "D" or "M" or "T"))
                { partial = true; break; }
                if (fields[0] is not (":100644" or ":100755" or ":000000") || fields[1] is not ("100644" or "100755" or "000000")) continue;
                Add(new(entries[i + 1], fields[4] == "A" ? null : fields[2], commit == null || fields[4] == "D" ? null : fields[3], fields[4] == "D"));
            }
        }
        else if (revision != null || !(await Git(["symbolic-ref", "-q", "HEAD"])).Ok) throw Unavailable;
        if (commit == null)
        {
            string[] unborn = head.Ok ? [] : ["--cached"];
            var added = await Git(["ls-files", .. unborn, "--others", "--exclude-standard", "-z", "--", "."]);
            if (!added.Ok) throw Unavailable;
            foreach (var file in GitProcess.Entries(added.Output))
            {
                ct.ThrowIfCancellationRequested();
                Add(new(file, null, null));
                if (partial && pairs.Count == FileLimit) break;
            }
        }

        // Check sizes before reading any historical content. No path supplied by the browser reaches Git.
        var ids = pairs.Values.SelectMany(p => new[] { p.Before, p.After }).OfType<string>().Distinct().ToArray();
        var sizes = new Dictionary<string, int>();
        foreach (var chunk in ids.Chunk(32))
        {
            var metadata = await Git(["cat-file", "--batch-check"], string.Join('\n', chunk) + "\n");
            if (!metadata.Ok) throw Unavailable;
            foreach (var row in GitProcess.Lines(metadata.Output))
                if (row.Split(' ') is [var hash, "blob", var length] && int.TryParse(length, out var size) && size is >= 0 and <= RepoSources.MaxBytes)
                    sizes[hash] = size;
        }
        var budget = ByteLimit;
        async Task<string> Blob(string? hash)
        {
            if (hash == null) return "";
            if (!sizes.TryGetValue(hash, out var size) || (budget -= size) < 0) throw new IOException();
            var blob = await Git(["cat-file", "blob", hash]);
            if (!blob.Ok) throw new IOException();
            return blob.Output;
        }
        var changes = new List<Change>();
        foreach (var pair in pairs.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (budget <= 0 || changes.Count >= 256) { partial = true; break; }
            try
            {
                var before = await Blob(pair.Before);
                var after = "";
                var since = committed;
                if (commit != null) after = await Blob(pair.After);
                else
                {
                    var file = new FileInfo(Path.Combine(root, pair.File));
                    if (file.Exists)
                    {
                        if (file.Length > RepoSources.MaxBytes || (budget -= (int)file.Length) < 0) throw new IOException();
                        after = await File.ReadAllTextAsync(file.FullName, ct);
                        since = file.LastWriteTimeUtc;
                    }
                    else if (!pair.Deleted) { partial = true; continue; }
                }
                if (before == after) continue;
                if (before.Contains('\0') || after.Contains('\0') || before.Contains('\uFFFD') || after.Contains('\uFFFD')) { partial = true; continue; }
                Dictionary<ContractCode.Key, ContractCode.Definition> Parse(string text) => ContractCode.Declarations(pair.File,
                    SecretRules.Redact(text.TrimStart('\uFEFF'), false, policy.Keys, (_, _) => "_"), ct);
                var old = Parse(before);
                var current = Parse(after);
                foreach (var key in old.Keys.Union(current.Keys))
                {
                    var a = old.GetValueOrDefault(key);
                    var b = current.GetValueOrDefault(key);
                    if (a?.Signature == b?.Signature) continue;
                    if (changes.Count == 256) { partial = true; break; }
                    changes.Add(new(key.Kind, key.Name, a == null ? "added" : b == null ? "removed" : "changed", pair.File, (b ?? a)!.Line, since));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RegexMatchTimeoutException or System.Text.Json.JsonException) { partial = true; }
        }
        return new(commit, changes, partial);
    }
}
