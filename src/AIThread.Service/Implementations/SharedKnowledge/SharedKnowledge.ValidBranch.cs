namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    private bool ValidBranch(string value) => value is { Length: > 0 and <= 512 } && value[0] != '/'
        && !value.Contains("..", StringComparison.Ordinal) && !value.Contains("//", StringComparison.Ordinal)
        && value.All(c => char.IsLetterOrDigit(c) || c is '/' or '-' or '_' or '.' or '+') && Clean(value);
}
