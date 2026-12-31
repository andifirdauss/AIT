using System.Text.Json.Serialization;

namespace AIThread.Common.DTOs;

// Evidence is historical, never a claim that the CLI is still active.
[JsonConverter(typeof(JsonStringEnumConverter<AdapterObservation>))]
public enum AdapterObservation
{
    [JsonStringEnumMemberName("unknown")] Unknown,
    [JsonStringEnumMemberName("recent")] Recent,
    [JsonStringEnumMemberName("stale")] Stale
}

public sealed record AdapterRuntimeDto(AdapterObservation Loaded, AdapterObservation Connected,
    DateTimeOffset? LastLoadedAt, DateTimeOffset? LastConnectedAt)
{
    public static AdapterRuntimeDto Unknown { get; } = new(AdapterObservation.Unknown, AdapterObservation.Unknown, null, null);
    public string? Proof => LastConnectedAt.HasValue ? "sse" : null;
}
