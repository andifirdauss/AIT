using System.Text.RegularExpressions;

namespace AIThread.Service.Git;

public sealed partial class DeploymentService
{
    [GeneratedRegex(@"\b(?:(?:bearer|basic)\s+|[\w.-]*(?:token|password|passwd|pwd|api[_-]?key|secret|credential)\s*[:=]\s*)[^\r\n]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Credentials();
}
