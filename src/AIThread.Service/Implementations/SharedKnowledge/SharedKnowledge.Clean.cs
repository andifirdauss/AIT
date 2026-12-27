using AIThread.Service.Security;

namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    // Also apply the built-in rules if this installation disables masking or exempts a known credential.
    private bool Clean(string value) => !value.Contains(SecretRules.PlaceholderPrefix, StringComparison.Ordinal)
        && SecretRules.Redact(value, true, null, static (_, _) => "") == value && secrets.Redact(value) == value;
}
