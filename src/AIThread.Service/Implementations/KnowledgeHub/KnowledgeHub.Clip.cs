namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static string Clip(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";
}
