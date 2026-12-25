using System.Text.Json;

namespace AIThread.Service.Memory;

public sealed partial class ModuleSummaryWriter
{
    private static Replay ReadReplay(IEnumerable<string?> summaries)
    {
        // Only the primary summary's draft can stand in for its description during a merge.
        using var rows = summaries.GetEnumerator();
        var replay = rows.MoveNext() && rows.Current is { } primary ? Parse(primary) : new Replay([], null);
        while (rows.MoveNext())
            if (rows.Current is { } json) replay.Skipped.UnionWith(Parse(json).Skipped);
        return replay;

        static Replay Parse(string json) => JsonSerializer.Deserialize<Replay>(json) ?? throw new JsonException("Missing summary replay state.");
    }
}
