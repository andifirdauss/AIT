using System.Text.Json.Nodes;
using AIThread.Service.Security;

namespace AIThread.Service.Interfaces;

// Masks secrets before text reaches a model and writes them back when AIT writes a file or calls a tool (SecretGuard).
public interface ISecretGuard
{
    bool Enabled { get; }

    // An opaque vault/settings identity, not a key or a secret. A disabled or allow-listed guard cannot share evidence.
    internal (object Identity, int KnownVersion)? EvidenceScope { get; }

    // A speculative read must not learn secrets, write a key or alter the thread's masking counters.
    internal bool CanPrepare(string path, string content, IReadOnlyCollection<string> extraKeys);

    // Requests forwarded without orchestration (passthrough) are masked too.
    bool MaskPassthrough { get; }

    // Distinct secrets masked in the current tally (BeginTally), 0 outside one.
    int TallyCount { get; }

    void Configure(bool enabled, bool maskPassthrough);

    string Redact(string text);

    string? RedactNullable(string? text);

    string RedactFile(string path, string content, IReadOnlyCollection<string>? extraKeys = null);

    void RedactMessages(JsonArray messages);

    int RedactJson(JsonNode? node);

    void Learn(string path, string content, IReadOnlyCollection<string>? extraKeys = null);

    SecretRestore Restore(string text);

    SecretRestore RestoreJson(JsonNode? node, string? filePath = null);

    IDisposable BeginTally();

    SecurityCounters GetCounters();

    // The values masked since AIT started, for the list in Setting → Keamanan & privasi.
    IReadOnlyList<SecretSighting> GetSightings();

    // Values marked as not secret, by placeholder id: no longer masked.
    void SetAllowed(IEnumerable<string> ids);

    string? Reveal(string id);

    // Masks one known value under a label of its own (a sensitive database column, "pii-email"): the model sees the
    // placeholder, and AIT writes the value back wherever it restores placeholders (tool arguments, a change_database
    // statement). Masks whether or not secret masking is on in the settings.
    string Protect(string label, string value);
}
