using System.Diagnostics;
using System.Text;
using AIThread.Service.Interfaces;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

// A turn sees the previous set, never its own speculative preparation. The underlying store remains the only
// cache of text. Validate even before a direct read (e.g. an executor reference with no new planner brief).
internal sealed class SessionWorkingSet(EvidenceStore store, WorkspaceScope scope, ISecretGuard guard,
    string repository, string? branch, string? commit)
{
    private readonly Lock _gate = new();
    private readonly WorkingInputs _inputs = new(scope);
    private readonly (WorkingFile[] Files, Dictionary<string, HashSet<string>> Links) _previous = store.Previous();
    private bool _checked;

    private enum State { Changed, Missing, Configuration, Affected, Current, Unavailable }
    private sealed record Item(WorkingFile Prior, EvidenceFile? File, State State);

    internal bool CanRead()
    {
        if (repository != WorkingInputs.Repository(scope.Root, branch, commit)) return false;
        lock (_gate)
        {
            if (!_checked && _previous.Files.Length > 0) Inspect(scope, default);
            return true;
        }
    }

    internal void Observe(EvidenceFile file, int? first, int? last, long epoch, bool outline = false)
    {
        if (file.Display.Length > 400 || file.Display.Any(char.IsControl) ||
            !guard.CanPrepare(file.Full, file.Display, scope.Secrets.Keys)) return;
        lock (_gate)
        {
            if (_inputs.Stamp(file.Full) is { } stamp)
                store.Observe(new(file.Key, file.Display, file.Version, stamp, first, last) { Outline = outline }, epoch);
        }
    }

    private Dictionary<string, Item> Inspect(WorkspaceScope current, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        var inputs = new WorkingInputs(current);
        var items = new Dictionary<string, Item>();
        var policy = EvidenceFile.PolicyStamp(current);
        foreach (var prior in _previous.Files)
        {
            token.ThrowIfCancellationRequested();
            var item = new Item(prior, null, State.Unavailable);
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds < 350 && prior.Version.Policy == policy &&
                guard.EvidenceScope is { } security && prior.Version.Guard == security.Identity && prior.Version.KnownVersion == security.KnownVersion)
            {
                if (EvidenceFile.Open(current, prior.Display, guard) is { } file && file.Key == prior.Key &&
                    file.Version.Policy == policy && inputs.Stamp(file.Full, token) is { } stamp)
                {
                    var state = prior.Version.Content != file.Version.Content ? State.Changed :
                        prior.Inputs != stamp ? State.Configuration : prior.Affected ? State.Affected : State.Current;
                    item = new(prior, file, state);
                }
                else if (current.TryResolve(prior.Display, out var full, out _) && !current.IsIgnoredPath(prior.Display) && !File.Exists(full))
                    item = new(prior, null, State.Missing);
            }
            items.Add(prior.Key, item);
        }

        // Only callers of a stale file need another look, not everything that file used to call.
        bool propagated;
        do
        {
            propagated = false;
            foreach (var (caller, dependencies) in _previous.Links)
                if (items[caller].State == State.Current && dependencies.Any(key => items[key].State != State.Current))
                {
                    items[caller] = items[caller] with { State = State.Affected };
                    propagated = true;
                }
        } while (propagated);
        foreach (var item in items.Values)
            if (item.State != State.Current) store.Reject(item.Prior);
        _checked = true;
        return items;
    }

    internal string Brief(WorkspaceScope current, IEnumerable<string> candidates, IReadOnlySet<string> included, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_previous.Files.Length == 0 || guard.EvidenceScope is not { } security ||
            repository != WorkingInputs.Repository(scope.Root, branch, commit) || EvidenceFile.PolicyStamp(current) is not { } policy) return string.Empty;
        Dictionary<string, Item> items;
        lock (_gate) items = Inspect(current, token);

        var focus = new HashSet<string>();
        var named = false;
        foreach (var path in candidates.Take(40))
        {
            named = true;
            if (!current.TryNormalize(path, out var full, out _)) continue;
            var key = EvidenceFile.PathKey(full);
            if (items.ContainsKey(key)) focus.Add(key);
        }
        if (named && focus.Count == 0) return string.Empty;
        if (named)
        {
            // Expand a named file only to the part of the previous investigation connected to it.
            int count;
            do
            {
                count = focus.Count;
                foreach (var (caller, dependencies) in _previous.Links)
                    if (focus.Contains(caller) || dependencies.Overlaps(focus))
                    {
                        focus.Add(caller);
                        focus.UnionWith(dependencies);
                    }
            } while (focus.Count != count);
        }

        var ordered = items.Values.Where(i => i.State != State.Unavailable && (!named || focus.Contains(i.Prior.Key)))
            .OrderBy(i => i.State).ToArray();
        if (ordered.Length == 0) return string.Empty;
        var result = new StringBuilder();
        var dependencyCount = 0;
        foreach (var item in ordered)
        {
            var file = item.Prior;
            var status = included.Contains(file.Display) ? "already inlined" : item.State switch
            {
                State.Changed => "re-read: changed", State.Missing => "locate: missing or moved",
                State.Configuration => "re-read: configuration or manifest changed",
                State.Affected => "re-check: affected caller", _ => "unchanged"
            };
            var line = $"- {status} | {file.Role()} | {file.Display}";
            if (item.State == State.Current && _previous.Links.TryGetValue(file.Key, out var links))
            {
                var currentLinks = links.Where(k => items[k].State == State.Current).ToArray();
                dependencyCount += currentLinks.Length;
                var dependencies = string.Join(", ", currentLinks.Take(3).Select(k => items[k].Prior.Display));
                if (dependencies.Length > 0) line += " | possible dependencies: " + dependencies;
            }
            if (result.Length + line.Length + 1 <= limit) result.Append(line).Append('\n');
        }
        var counts = $"Files inspected: {ordered.Length}; changed or missing: {ordered.Count(i => i.State is State.Changed or State.Missing)}; possible dependency links: {dependencyCount}.\n";
        if (result.Length + counts.Length <= limit) result.Append(counts);
        var used = 0;
        var reused = 0;
        foreach (var item in ordered)
        {
            token.ThrowIfCancellationRequested();
            if (used == 6 || result.Length >= limit) break;
            if (item.State != State.Current || item.Prior.Outline || included.Contains(item.Prior.Display) || item.File is not { } file ||
                store.Preview(file, item.Prior.First, item.Prior.Last, Math.Min(1_400, limit - result.Length - 1)) is not { } preview) continue;
            result.Append(preview).Append('\n');
            used++;
            reused += preview.Length;
        }
        if (guard.EvidenceScope != security || repository != WorkingInputs.Repository(scope.Root, branch, commit) ||
            policy != EvidenceFile.PolicyStamp(current)) return string.Empty;
        ThreadBenchmark.Current?.ContextReused(reused);
        return result.ToString();
    }
}
