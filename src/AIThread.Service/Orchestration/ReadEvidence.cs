using System.Security.Cryptography;
using System.Runtime.InteropServices;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Security;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

// Only complete, canonical read_file lines are sliceable. Never infer the covered range from
// the requested end: the tool clamps to EOF/600 lines and may clip even the first line.
internal sealed record ReadEvidence(int First, int Total, bool Extracted, string[] Lines, int Cost)
{
    internal int Last => First + Lines.Length - 1;

    internal static ReadEvidence? Parse(string display, string output, int? first, int? last)
    {
        if (output == $"File: {display} (empty)") return new(1, 0, false, [], output.Length);
        if (output.Length > WorkspaceTools.MaxOutputChars || !output.EndsWith('\n')) return null;
        var headerEnd = output.IndexOf('\n');
        var header = output.AsSpan(0, headerEnd);
        var marker = header.LastIndexOf(" of ", StringComparison.Ordinal);
        if (marker < 0 || header[^1] != ')' || marker + 4 >= header.Length - 1 ||
            !int.TryParse(header[(marker + 4)..^1], out var total) || total is <= 0 or > 20_000_000) return null;
        var (from, to) = WorkspaceTools.ReadRange(total, first, last);
        var extracted = header.StartsWith($"File: {display} (extracted text, ", StringComparison.Ordinal);
        var lines = new string[to - from + 1];
        var text = output.AsSpan(headerEnd + 1);
        for (var i = 0; i < lines.Length; i++)
        {
            var end = text.IndexOf('\n');
            if (end < 0) return null;
            var separator = text[..end].IndexOf("| ", StringComparison.Ordinal);
            if (separator < 0 || !int.TryParse(text[..separator], out var line) || line != from + i) return null;
            lines[i] = text[(separator + 2)..end].ToString();
            text = text[(end + 1)..];
        }
        return WorkspaceTools.FormatRead(display, extracted, total, from, lines) == output
            ? new(from, total, extracted, lines, output.Length) : null;
    }
}

// Files and policies use a content stamp too: editors and branch switches can preserve all timestamps and the size.
internal readonly record struct EvidenceVersion(string Content, string Policy, object? Guard, int KnownVersion);
internal readonly record struct EvidenceFile(string Full, string Display, string Key, EvidenceVersion Version)
{
    internal static string PathKey(string full) => Hash(OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full);
    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(value.AsSpan())));

    internal static EvidenceFile? Open(WorkspaceScope scope, string? path, ISecretGuard? guard, long maxBytes = WorkspaceTools.MaxReadFileBytes)
    {
        var security = guard?.EvidenceScope;
        if ((guard is not null && security is null) || !scope.TryNormalize(path, out var full, out _) || !scope.IsInside(full)) return null;
        var display = scope.ToRelative(full);
        if (display.StartsWith("../", StringComparison.Ordinal) || display.Contains('\n') || display.Contains('\r') ||
            !CallSiteSearch.IsReadable(scope, full) || SecretPaths.IsProtected(full, null, null)) return null;
        try
        {
            var policy = PolicyStamp(scope);
            if (policy is null || (policy.Length != 0 && SecretPaths.IsProtected(full, scope.Root, SecretPolicy.Load(scope.Root)))) return null;
            if (Digest(full, maxBytes) is not { } digest) return null;
            return new(full, display, PathKey(full), new(digest, policy, security?.Identity, security?.KnownVersion ?? 0));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    internal static string? PolicyStamp(WorkspaceScope scope)
    {
        var config = Path.Combine(scope.Root, ProjectKeyResolver.OverrideFile);
        try
        {
            if (!File.Exists(config)) return string.Empty;
            if ((File.GetAttributes(config) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(Path.GetDirectoryName(config)!) & FileAttributes.ReparsePoint) != 0) return null;
            return Digest(config, WorkspaceTools.MaxReadFileBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    internal static string? Digest(string path, long maxBytes) => Digest(path, ref maxBytes);

    internal static string? Digest(string path, ref long remaining)
    {
        using var stream = File.OpenRead(path);
        remaining -= stream.Length;
        if (remaining < 0) return null;
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

// The recorder owns a private store unless an explicit session, workspace, project and vault match.
// Sharing stops after idle expiry or eviction. No conversations, arguments, absolute paths or vaults are retained.
internal sealed partial class EvidenceStore
{
    private const int MaxSessions = 16, MaxEntries = 96, MaxEvidenceChars = 240_000;
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(15);
    private static readonly Lock SessionsGate = new();
    private static readonly Dictionary<(Guid Project, ThreadSource Source, string Key, object Vault), EvidenceStore> Sessions = [];
    private readonly Lock _gate = new();
    private readonly LinkedList<Entry> _entries = new();
    private DateTime _lastUsed;
    private int _characters;
    private long _epoch;
    internal long Epoch => Interlocked.Read(ref _epoch);

    private sealed record Entry(string Key, EvidenceVersion Version, ReadEvidence Slice);

    private string? _repository;

    internal static EvidenceStore ForSession(Guid project, ThreadSource source, string session, string key, string root, string workspace,
        object vault, string repository)
    {
        var partition = (project, source, EvidenceFile.Hash($"{session.Length}:{session}{key.Length}:{key}{EvidenceFile.PathKey(root)}{EvidenceFile.PathKey(workspace)}"), vault);
        lock (SessionsGate)
        {
            var now = DateTime.UtcNow;
            foreach (var expired in Sessions.Where(s => now - s.Value._lastUsed >= Idle).Select(s => s.Key).ToArray()) Sessions.Remove(expired);
            if (!Sessions.TryGetValue(partition, out var cache) || cache._repository != repository)
            {
                if (cache is null && Sessions.Count >= MaxSessions) Sessions.Remove(Sessions.MinBy(s => s.Value._lastUsed).Key);
                Sessions[partition] = cache = new() { _repository = repository };
            }
            cache._lastUsed = now;
            return cache;
        }
    }

    internal void Invalidate(string full)
    {
        var key = EvidenceFile.PathKey(full);
        Remove(key, true);
        lock (SessionsGate)
            foreach (var store in Sessions.Values)
                if (store != this) store.Remove(key, false);
    }

    private void Remove(string key, bool own)
    {
        lock (_gate)
        {
            var changed = false;
            for (var node = _entries.First; node is not null;)
            {
                var next = node.Next;
                if (node.Value.Key == key)
                {
                    _characters -= node.Value.Slice.Cost;
                    _entries.Remove(node);
                    changed = true;
                }
                node = next;
            }
            if (own || changed) Interlocked.Increment(ref _epoch);
        }
    }

    internal void Save(EvidenceFile file, ReadEvidence slice, long epoch)
    {
        lock (_gate)
        {
            if (_epoch != epoch || slice.Cost > MaxEvidenceChars) return;
            // The speculative reader and the first real read may finish together. Keep each covered span only once.
            for (var node = _entries.Last; node is not null;)
            {
                var previous = node.Previous;
                var saved = node.Value;
                if (saved.Key == file.Key)
                {
                    if (saved.Version == file.Version && saved.Slice.First <= slice.First && saved.Slice.Last >= slice.Last) return;
                    if (saved.Version != file.Version || saved.Slice.First >= slice.First && saved.Slice.Last <= slice.Last)
                    {
                        _characters -= saved.Slice.Cost;
                        _entries.Remove(node);
                    }
                }
                node = previous;
            }
            while (_entries.Count >= MaxEntries || _characters + slice.Cost > MaxEvidenceChars)
            {
                _characters -= _entries.First!.Value.Slice.Cost;
                _entries.RemoveFirst();
            }
            _entries.AddLast(new Entry(file.Key, file.Version, slice));
            _characters += slice.Cost;
        }
    }

    internal string? Preview(EvidenceFile file, int? first, int? last, int budget)
    {
        if (budget < file.Display.Length + 120) return null;
        lock (_gate)
        {
            for (var node = _entries.Last; node is not null; node = node.Previous)
            {
                var entry = node.Value;
                if (entry.Key != file.Key || entry.Version != file.Version) continue;
                var slice = entry.Slice;
                if (slice.Total == 0) return WorkspaceTools.FormatRead(file.Display, false, 0, 1, []);
                var (from, to) = WorkspaceTools.ReadRange(slice.Total, first, last);
                if (slice.First > from || slice.Last < from) continue;
                var lines = slice.Lines.AsSpan(from - slice.First, Math.Min(to, slice.Last) - from + 1);
                var count = 0;
                var cost = file.Display.Length + 120; // Header, line-range numbers and continuation notice.
                foreach (var line in lines)
                {
                    cost += line.Length + 12;
                    if (count == 24 || cost > budget) break;
                    count++;
                }
                if (count == 0) continue;
                var text = WorkspaceTools.FormatRead(file.Display, slice.Extracted, slice.Total, from, lines[..count]);
                if (text.Length <= budget) return text;
            }
        }
        return null;
    }

    // Only plan a gap for one contiguous hole. More holes would cost multiple whole-file masking passes.
    internal string? Find(EvidenceFile file, int? first, int? last, out (int From, int To)? gap)
    {
        gap = null;
        lock (_gate)
        {
            ReadEvidence? metadata = null;
            string[]? merged = null;
            var from = 0;
            var to = 0;
            for (var node = _entries.Last; node is not null; node = node.Previous)
            {
                var entry = node.Value;
                if (entry.Key != file.Key || entry.Version != file.Version) continue;
                var slice = entry.Slice;
                if (metadata is null)
                {
                    metadata = slice;
                    (from, to) = WorkspaceTools.ReadRange(slice.Total, first, last);
                }
                if (slice.Total != metadata.Total || slice.Extracted != metadata.Extracted) return null;
                if (slice.First <= from && slice.Last >= to)
                    return WorkspaceTools.FormatRead(file.Display, slice.Extracted, slice.Total, from, slice.Lines.AsSpan(from - slice.First, to - from + 1));
                var start = Math.Max(from, slice.First);
                var end = Math.Min(to, slice.Last);
                if (end < start) continue;
                merged ??= new string[to - from + 1];
                Array.Copy(slice.Lines, start - slice.First, merged, start - from, end - start + 1);
            }
            if (merged is null || metadata is null) return null;
            var missing = Array.IndexOf(merged, null);
            if (missing == -1) return WorkspaceTools.FormatRead(file.Display, metadata.Extracted, metadata.Total, from, merged);
            var endMissing = Array.LastIndexOf(merged, null);
            for (var i = missing; i <= endMissing; i++) if (merged[i] is not null) return null;
            gap = (from + missing, from + endMissing);
            return null;
        }
    }
}
