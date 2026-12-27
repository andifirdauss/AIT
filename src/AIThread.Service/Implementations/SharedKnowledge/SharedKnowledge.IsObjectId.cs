namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    private static bool IsObjectId(string value) => value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigit)
        && value.Any(c => c != '0');
}
