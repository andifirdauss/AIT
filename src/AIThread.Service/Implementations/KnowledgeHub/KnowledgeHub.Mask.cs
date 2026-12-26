using System.Text.RegularExpressions;
using AIThread.Service.Security;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    // Always apply the built-in patterns at the desktop boundary, even if proxy masking is disabled.
    private string Mask(string value, IReadOnlyCollection<string>? extraKeys = null)
    {
        var text = SecretRules.Redact(secrets.Redact(value), true, extraKeys, (_, _) => "[REDACTED]");
        // A report is prose, so dotenv assignments may follow a sentence instead of starting a line.
        return InlineValue().Replace(text, m => SecretRules.IsSecretKey(m.Groups["key"].Value, extraKeys)
            ? m.Groups["key"].Value + "=[REDACTED]" : m.Value);
    }
}
