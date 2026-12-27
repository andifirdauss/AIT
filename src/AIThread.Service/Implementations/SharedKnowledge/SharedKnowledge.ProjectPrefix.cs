namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    internal static string ProjectPrefix(string key) => Hash(key)[..32];
}
