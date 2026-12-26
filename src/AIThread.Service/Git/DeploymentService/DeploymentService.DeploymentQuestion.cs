using System.Text.RegularExpressions;

namespace AIThread.Service.Git;

public sealed partial class DeploymentService
{
    [GeneratedRegex(@"\b(?:(?:di[- ]?)?deploy(?:ed|ing|ments?)?|prod|production|produksi|live|staging|rollback|rolled[ _-]back|release[ds]?|(?:di)?rilis|versi(?:nya)?|versions?|rollout|go[- ]live|ci/cd)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex DeploymentQuestion();
}
