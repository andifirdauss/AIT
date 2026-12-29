using System.Text.RegularExpressions;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Security;

public sealed partial class SecretGuard
{
    bool ISecretGuard.CanPrepare(string path, string content, IReadOnlyCollection<string> extraKeys)
    {
        if (!_enabled || _allowed.Count != 0) return false;
        try
        {
            if (!_distinctive.IsEmpty && DistinctivePattern()?.IsMatch(content) == true) return false;
            return SecretRules.Redact(content, SecretRules.IsConfigFile(path), extraKeys, static (_, _) => string.Empty) == content;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
