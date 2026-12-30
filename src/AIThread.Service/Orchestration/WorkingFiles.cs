using AIThread.Common.Enums;
using AIThread.Service.Memory;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

// The working set stores relative names of real reads only, not tool arguments, warmup results, search hits,
// model summaries or additional source text. Line references are hints derived from already masked evidence.
internal sealed record WorkingFile(string Key, string Display, EvidenceVersion Version, string Inputs, int? First, int? Last)
{
    internal bool Affected { get; init; }
    internal bool Outline { get; init; }
    internal (int? First, int? Last)[] Earlier { get; init; } = [];
    internal string Role()
    {
        var name = Path.GetFileName(Display);
        var stem = CodeMapHeuristics.FileStem(name);
        if (WorkingInputs.IsInput(name) || stem.EndsWith("Options", StringComparison.Ordinal) ||
            stem.EndsWith("Settings", StringComparison.Ordinal)) return "Configuration";
        if (stem.EndsWith("Consumer", StringComparison.Ordinal)) return "Consumer";
        if (stem.EndsWith("Publisher", StringComparison.Ordinal)) return "Publisher";
        if (stem is "Program" or "Startup" or "DependencyInjection" or "main" || stem.EndsWith("Extensions", StringComparison.Ordinal))
            return "Entry point";
        return CodeMapHeuristics.Layer(Display) switch
        {
            MemoryLayer.Entry => "Entry point", { } layer => layer.ToString(), null => "Source"
        };
    }
}

internal sealed partial class EvidenceStore
{
    private const int MaxWorkingFiles = 24;
    private readonly List<WorkingFile> _files = [];

    internal void Observe(WorkingFile file, long epoch)
    {
        lock (_gate)
        {
            if (epoch != _epoch) return;
            var index = _files.FindIndex(f => f.Key == file.Key);
            if (index >= 0)
            {
                var previous = _files[index];
                if (!previous.Outline && !previous.Affected && previous.Version == file.Version && previous.Inputs == file.Inputs)
                {
                    if (file.Outline) return;
                    var same = previous.First == file.First && previous.Last == file.Last;
                    file = file with { Earlier = same ? previous.Earlier : [(previous.First, previous.Last), .. previous.Earlier.Take(7)] };
                }
                _files.RemoveAt(index);
            }
            if (_files.Count == MaxWorkingFiles) _files.RemoveAt(0);
            _files.Add(file);
        }
    }

    // Don't revoke a concurrent fresh observation. Affected callers remain marked until actually inspected,
    // even after the original changed dependency has been read again or its excerpts have been evicted.
    internal void Reject(WorkingFile prior)
    {
        lock (_gate)
        {
            var index = _files.FindIndex(f => ReferenceEquals(f, prior));
            if (index < 0) return;
            if (!prior.Affected) _files[index] = prior with { Affected = true };
            Remove(prior.Key, false);
        }
    }

    // Take a snapshot before this turn's speculative reads or inlining. Links are tentative: a name match is
    // useful to prioritize checking a caller but cannot establish a binding or prove that no other caller exists.
    internal (WorkingFile[] Files, Dictionary<string, HashSet<string>> Links) Previous()
    {
        WorkingFile[] files;
        Entry[] entries;
        lock (_gate)
        {
            // A warmup, unsafe display name, evicted file or incomplete input stamp must never implement
            // a cross-turn hit behind the validation path. Keep the ordinary per-turn cache unrestricted.
            for (var node = _entries.First; node is not null;)
            {
                var next = node.Next;
                var entry = node.Value;
                if (!_files.Exists(f => f.Key == entry.Key && f.Version == entry.Version && !f.Outline && !f.Affected))
                {
                    _characters -= entry.Slice.Cost;
                    _entries.Remove(node);
                }
                node = next;
            }
            if (_files.Count == 0) return ([], []);
            files = [.. _files];
            entries = [.. _entries];
        }
        Array.Reverse(files);
        var links = new Dictionary<string, HashSet<string>>();
        var names = files.Select(f => (f.Key, Name: Path.GetFileNameWithoutExtension(f.Display)))
            .Where(f => f.Name.Length >= 3).ToArray();
        foreach (var entry in entries)
        {
            var file = Array.Find(files, f => f.Key == entry.Key && f.Version == entry.Version);
            if (file is null || file.Outline || entry.Slice.Extracted) continue;
            var (from, to) = WorkspaceTools.ReadRange(entry.Slice.Total, file.First, file.Last);
            for (var line = entry.Slice.First; line <= entry.Slice.Last; line++)
            {
                if ((line < from || line > to) && !EarlierRange(file, entry.Slice.Total, line)) continue;
                var text = entry.Slice.Lines[line - entry.Slice.First];
                foreach (var (key, name) in names)
                {
                    if (key == file.Key || !Mentions(text, name)) continue;
                    if (!links.TryGetValue(file.Key, out var dependencies)) links[file.Key] = dependencies = [];
                    dependencies.Add(key);
                }
            }
        }
        return (files, links);

        static bool EarlierRange(WorkingFile file, int total, int line)
        {
            foreach (var range in file.Earlier)
            {
                var (from, to) = WorkspaceTools.ReadRange(total, range.First, range.Last);
                if (line >= from && line <= to) return true;
            }
            return false;
        }

        static bool Mentions(string text, string name)
        {
            for (var i = text.IndexOf(name, StringComparison.Ordinal); i >= 0; i = text.IndexOf(name, i + name.Length, StringComparison.Ordinal))
            {
                var end = i + name.Length;
                if ((i == 0 || !Identifier(text[i - 1])) && (end == text.Length || !Identifier(text[end]))) return true;
            }
            return false;
            static bool Identifier(char c) => char.IsLetterOrDigit(c) || c == '_';
        }
    }
}
