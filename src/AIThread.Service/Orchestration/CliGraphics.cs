using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

// Fixed-width, single-cell glyphs. These also work inside a Markdown code fence without ANSI.
public static class CliGraphics
{
    public static string Bar(long value, long total, int width = 16)
    {
        if (width <= 0) return string.Empty;
        if (total <= 0 || value <= 0) return new string('░', width);
        if (value >= total) return new string('█', width);
        // Never paint a full bar before the last task finishes.
        var filled = Math.Min(width - 1, Math.Max(1, (int)((double)value / total * width)));
        return new string('█', filled) + new string('░', width - filled);
    }

    public static string Timeline(DateTime start, DateTime end, DateTime first, DateTime last, int width) =>
        Timeline(start.Ticks, end.Ticks, first.Ticks, last.Ticks, width);

    internal static string Timeline(long start, long end, long first, long last, int width)
    {
        if (width <= 0) return string.Empty;
        if (last <= first || end < start || end < first || start > last) return new string(' ', width);
        var scale = (double)width / (last - first);
        var offset = Math.Clamp((int)((Math.Max(first, start) - first) * scale), 0, width - 1);
        var stop = Math.Clamp((int)Math.Ceiling((Math.Min(last, end) - first) * scale), offset + 1, width);
        return new string(' ', offset) + new string('█', stop - offset) + new string(' ', width - stop);
    }

    public static string Usage(long input, long output, long cached, bool visual)
    {
        var counts = visual ? $"↑ {FinalReport.Tokens(input)}  ↓ {FinalReport.Tokens(output)}"
            : Lang.T($"Masuk {input} / keluar {output}", $"Input {input} / output {output}");
        if (input <= 0 || cached <= 0) return counts;
        var hit = Math.Min(cached, input);
        var bar = visual ? Bar(hit, input, 10) + " " : string.Empty;
        return $"{counts}  Cache {bar}{(int)(100d * hit / input)}%";
    }
}
