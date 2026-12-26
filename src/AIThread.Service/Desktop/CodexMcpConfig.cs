using System.Text.Json.Nodes;
using AIThread.Common.Localization;
using AIThread.Service.Implementations.Cli;
using AIThread.Service.Models;
using Tomlyn;
using Tomlyn.Model;

namespace AIThread.Service.Desktop;

// Only parse to validate. Never serialize the user's settings or include TOML diagnostics (possibly secrets) in warnings.
internal static class CodexMcpConfig
{
    internal const string FileName = ".codex/config.toml";

    internal static string? Merge(string name, string? current, DesktopRegistration? prior, JsonNode? next)
    {
        var text = current ?? "";
        var newline = ManagedTextBlock.NewLine(prior is null ? current : prior.Original);
        var begin = $"# >>> AIT Knowledge Hub {name} >>>";
        var end = $"# <<< AIT Knowledge Hub {name} <<<";
        var offset = text.Length;
        var length = 0;
        var separator = "";
        Validate(text, name, prior?.Installed);
        if (prior is null)
        {
            if (text.Contains(begin) || text.Contains(end)) throw Conflict();
            if (text.Length != 0 && !text.EndsWith('\n')) separator = newline;
        }
        else
        {
            var installed = Block(prior.Installed);
            offset = text.IndexOf(installed, StringComparison.Ordinal);
            if (offset < 0 || offset > 0 && text[offset - 1] != '\n' ||
                offset != text.IndexOf(begin, StringComparison.Ordinal) || offset != text.LastIndexOf(begin, StringComparison.Ordinal) ||
                text.IndexOf(end, StringComparison.Ordinal) != text.LastIndexOf(end, StringComparison.Ordinal)) throw Conflict();
            if (JsonNode.DeepEquals(prior.Installed, next)) return current;
            length = installed.Length;
            // Restore even an absent file, an empty file or a missing final newline exactly.
            if (next is null && offset + length == text.Length)
            {
                var original = prior.Original ?? "";
                var prefix = original.Length != 0 && !original.EndsWith('\n') ? original + newline : original;
                if (text.AsSpan(0, offset).SequenceEqual(prefix)) return prior.Original;
            }
        }
        var replacement = next is null ? "" : separator + Block(next);
        var updated = string.Concat(text.AsSpan(0, offset), replacement, text.AsSpan(offset + length));
        Validate(updated, name, next);
        return updated;

        string Block(JsonNode entry)
        {
            var command = Quote(entry["command"]!);
            var args = string.Join(", ", entry["args"]!.AsArray().Select(arg => Quote(arg!)));
            return string.Join(newline, begin, $"[mcp_servers.{name}]", $"command = {command}", $"args = [{args}]", end, "");
        }

        // CheckProgram excludes control characters. Keep non-BMP paths literal rather than emitting JSON surrogate escapes.
        static string Quote(JsonNode value) => "\"" + value.GetValue<string>().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    internal static void Validate(string text, string name, JsonNode? expected)
    {
        TomlTable? root;
        try { root = TomlSerializer.Deserialize<TomlTable>(text); }
        catch (TomlException) { throw Conflict(); }
        object? server = null;
        if (root is not null && root.TryGetValue("mcp_servers", out var value))
        {
            if (value is not TomlTable { Kind: ObjectKind.Table } servers) throw Conflict();
            servers.TryGetValue(name, out server);
        }
        if (expected is null)
        {
            if (server is not null) throw Conflict();
            return;
        }
        // Even keys inserted *after* the end comment can extend this table. Never orphan or relocate them.
        if (server is not TomlTable { Count: 2 } table || !table.TryGetValue("command", out var command) ||
            !Equals(command, expected["command"]!.GetValue<string>()) || !table.TryGetValue("args", out var args) ||
            args is not TomlArray list || !list.SequenceEqual(expected["args"]!.AsArray().Select(a => a!.GetValue<string>())))
            throw Conflict();
    }

    private static AppValidationException Conflict() => new(Lang.T(
        "Periksa sintaks TOML, konflik entri MCP, atau perubahan pada blok AIT. File tidak diubah.",
        "Check TOML syntax, conflicting MCP entries or edits to the AIT block. The file was not changed."));
}
