using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Serialization;
using AIThread.Common.DTOs;
using Microsoft.Extensions.Caching.Memory;

namespace AIThread.API.Infrastructure;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AdapterReport(string Cli, int? Pid = null, Guid? ThreadId = null, Guid? Receipt = null, Guid? RequestId = null);

// Only the first SSE frame can supply a short-lived, single-use receipt. After a match keep
// only the observation time and an optional process hint, never a thread or session history.
public sealed class AdapterEvidence(TimeProvider clock) : IDisposable
{
    private static readonly TimeSpan Freshness = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ReceiptLifetime = TimeSpan.FromMinutes(1);
    private readonly MemoryCache _receipts = new(new MemoryCacheOptions { SizeLimit = 512 });
    private readonly Dictionary<string, Evidence> _last = new(StringComparer.Ordinal) { ["omp"] = default, ["opencode"] = default };
    private readonly record struct Receipt(string Cli, Guid ThreadId, DateTimeOffset ExpiresAt);
    private readonly record struct Observation(DateTimeOffset At, int? Pid);
    private readonly record struct Evidence(Observation? Loaded, Observation? Connected);

    public string? Issue(string? cli, Guid threadId)
    {
        if (cli is not ("omp" or "opencode")) return null;
        var id = Guid.NewGuid();
        _receipts.Set(id, new Receipt(cli, threadId, clock.GetUtcNow() + ReceiptLifetime),
            new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = ReceiptLifetime });
        return id.ToString("D");
    }

    public bool Record(AdapterReport report)
    {
        if (report.Cli is not ("omp" or "opencode") || report.Pid is <= 0 || report.RequestId == Guid.Empty) return false;
        lock (_last)
        {
            var seen = new Observation(clock.GetUtcNow(), report.Pid);
            var connected = _last[report.Cli].Connected;
            if (report.ThreadId.HasValue || report.Receipt.HasValue || report.RequestId.HasValue)
            {
                if (report.Receipt is not Guid key || !_receipts.TryGetValue(key, out Receipt receipt)
                    || receipt.Cli != report.Cli || receipt.ThreadId != report.ThreadId || receipt.ExpiresAt <= seen.At)
                    return false;
                _receipts.Remove(key);
                connected = seen;
            }
            _last[report.Cli] = new(seen, connected);
            return true;
        }
    }

    public IReadOnlyDictionary<string, AdapterRuntimeDto> Snapshot()
    {
        // Probe only on doctor, outside the lock. No process scan, timer, disk writes or periodic HTTP traffic.
        KeyValuePair<string, Evidence>[] snapshot;
        lock (_last) snapshot = _last.ToArray();
        var now = clock.GetUtcNow();
        var result = new Dictionary<string, AdapterRuntimeDto>(snapshot.Length);
        foreach (var (cli, evidence) in snapshot)
        {
            var loaded = State(evidence.Loaded, now);
            var connected = evidence.Loaded == evidence.Connected ? loaded : State(evidence.Connected, now);
            result[cli] = new(loaded, connected, evidence.Loaded?.At, evidence.Connected?.At);
        }
        return result;
    }

    private static AdapterObservation State(Observation? observation, DateTimeOffset now)
    {
        if (observation is not { } seen) return AdapterObservation.Unknown;
        if (seen.At > now || now - seen.At >= Freshness) return AdapterObservation.Stale;
        if (seen.Pid is not int pid) return AdapterObservation.Recent;
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited || process.StartTime.ToUniversalTime() > seen.At.UtcDateTime
                ? AdapterObservation.Stale : AdapterObservation.Recent;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return AdapterObservation.Stale; }
        catch (Exception ex) when (ex is Win32Exception or NotSupportedException) { return AdapterObservation.Unknown; }
    }

    public void Dispose() => _receipts.Dispose();
}
