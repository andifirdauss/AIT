namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static string Clip(string value, int max)
    {
        if (value.Length <= max) return value;
        var end = max - 1;
        if (end > 0 && char.IsHighSurrogate(value[end - 1])) end--;
        return value[..end] + "…";
    }
}
