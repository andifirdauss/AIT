using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIThread.Common.Localization;
using AIThread.Service.Desktop;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

// Only AIT-created questions carry this receipt through a pause. No model-provided question, label, description,
// answer string or permission is a preference. Native clients may show a redacted copy of the question.
internal sealed record TechnicalPrompt(Guid Thread, string Key, string Kind, string File, string Stamp,
    string[] Values, QuestionOption[] Options);

internal static partial class TechnicalChoices
{
    internal const string Brief = """
        Smart Question is enabled. For equivalent internal choices only, you may call ask_user alone with exactly three fields, no options or prose:
        {"question":"helper_case","evidence":"src/Example.cs","recommended":"PascalCase"}.
        helper_case = new private C# helper or local JS/TS helper (PascalCase, camelCase, snake_case); helper_body = new single-return private C# helper (expression, block); test_library = reuse the only existing unit test library in a .csproj (xunit, nunit, mstest) or package.json (jest, vitest, mocha). Use the relevant project-relative file named in the request or already read. Never install or change dependencies on this basis.
        Use normal questions for tradeoffs, public contracts, business rules, conflicting memory and risks. A style result is not consent. Keep all approval checks.
        """;

    internal static bool Enabled(WorkspaceScope scope)
    {
        var path = Path.Combine(scope.Root, ProjectKeyResolver.OverrideFile);
        try
        {
            if (!File.Exists(path)) return false;
            DesktopStore.CheckPath(path);
            if (ReadSmall(path) is not { } text) return false;
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, AllowDuplicateProperties = false
            });
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("smartQuestions", out var setting)
                && setting.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AppValidationException or JsonException or System.Text.DecoderFallbackException) { return false; }
    }

    internal static (PlannerToolOutcome Outcome, string? Activity)? TryResolve(JsonObject args, PlannerInput input, Guid thread,
        InvestigationLog investigation, JsonArray messages, ISecretGuard guard, CancellationToken token, string? directory = null)
    {
        var kind = PlannerToolRunner.Str(args, "question");
        if (kind is not ("helper_case" or "helper_body" or "test_library")) return null; // Never classify prose.
        if (!args.ContainsKey("evidence") && !args.ContainsKey("recommended")) return null;
        if (args.Count != 3 || PlannerToolRunner.Str(args, "evidence") is not { } file || PlannerToolRunner.Str(args, "recommended") is not { } recommended
            || !input.CanAsk || input.AnswerOnly || thread == Guid.Empty || input.Stream is { HasCommitted: true } || !Enabled(input.Scope)
            || !IsolatedLookup(messages)
            || investigation.WikiReads.Count != 0 || investigation.WikiReadFailures.Count != 0 || input.Impact is not null || input.Request.Images is { Count: > 0 }
            || Risk(input.Request.Prompt) || ImpactAnalysis.Needed(input) || file.Length > 300 || Risk(file)
            || input.LabelsFromSession?.Prompt is { } earlier && Risk(earlier)
            || (input.LabelsFromSession is not null || input.Files?.Contains(file, StringComparer.Ordinal) != true) && !investigation.FilePaths().Contains(file, StringComparer.Ordinal)
            || Inspect(input, kind, file, guard, token) is not { } evidence || !evidence.Values.Contains(recommended))
            return (Ask(kind), null);

        var selected = evidence.Preferred;
        var learned = false;
        if (kind != "test_library")
        {
            Dictionary<string, Vote>? previous;
            lock (PreferenceLock) previous = Load(input.Project.ProjectId, directory);
            if (previous is null) return (Ask(kind), null);
            var vote = previous.GetValueOrDefault(evidence.Key);
            var conflict = vote != null && (!evidence.Values.Contains(vote.Value) || selected is not null && selected != vote.Value);
            if (vote is { Count: 2 } && !conflict)
            {
                selected = vote.Value;
                learned = true;
            }
            else if (conflict || selected != recommended)
            {
                // Keep option order independent of stored identity: the next recommendation can be different.
                var values = evidence.Values.OrderByDescending(v => v == recommended).ToArray();
                var prompt = new TechnicalPrompt(thread, evidence.Key, kind, file, evidence.Stamp, values, values.Select(Option).ToArray());
                return (Ask(kind, prompt), null);
            }
        }
        if (selected is null || !learned && selected != recommended) return (Ask(kind), null);

        var label = Label(selected);
        var activity = learned
            ? Lang.T($"AIT mengikuti pilihan teknis berulang di proyek ini: {label}.", $"AIT reused a repeated technical choice for this project: {label}.")
            : Lang.T($"AIT mengikuti konvensi kode yang diperiksa: {label}.", $"AIT followed the verified project convention: {label}.");
        return (new($"AIT technical preference for {kind} only: {selected}. Not a developer reply or permission. Do not infer any other decision, dependency change or approval.", null), activity);
    }

    private static PlannerToolOutcome Ask(string kind, TechnicalPrompt? prompt = null)
    {
        var question = kind switch
        {
            "helper_case" => Lang.T("Gaya nama apa untuk helper internal baru?", "Which naming style should the new internal helper use?"),
            "helper_body" => Lang.T("Bagaimana menulis helper privat C# baru yang hanya mengembalikan satu nilai?",
                "How should the new private C# helper with a single return be written?"),
            _ => Lang.T("Library unit test yang sudah ada mana yang harus dipakai?", "Which existing unit test library should be reused?")
        };
        if (prompt is not null)
            question += Lang.T("\nAIT mengingat opsi yang sama bila dipilih lewat nomor di dua thread untuk gaya serupa di folder ini. Jawaban bebas tidak disimpan sebagai preferensi.",
                "\nAIT remembers the same option chosen by number in two threads for similar styles in this folder. Free-text answers are not saved as preferences.");
        return new(string.Empty, null, Question: new PlannerQuestion(question, prompt?.Options ?? []) { Technical = prompt });
    }

    // An ask performed alongside another tool has no established order with respect to that tool's evidence or
    // consent checks. Also decline after reading potentially conflicting memory, approvals or data in prior turns.
    private static bool IsolatedLookup(JsonArray messages)
    {
        if (messages.LastOrDefault() is not JsonObject turn || turn["role"]?.GetValue<string>() != "assistant" || turn["content"] is not null
            || turn["tool_calls"] is not JsonArray { Count: 1 } current || current[0]?["function"]?["name"]?.GetValue<string>() != PlannerTools.AskUser) return false;
        for (var i = 0; i < messages.Count - 1; i++)
        {
            if (messages[i]?["tool_calls"] is not JsonArray calls) continue;
            foreach (var call in calls)
                if (call?["function"]?["name"]?.GetValue<string>() is not (PlannerTools.ListDirectory or PlannerTools.FindFiles or PlannerTools.SearchText
                    or PlannerTools.ReadFile or PlannerTools.FindSymbol or PlannerTools.FindReferences or PlannerTools.FindCalls or PlannerTools.CodeOutline
                    or PlannerTools.FunctionCalls or PlannerTools.Investigate or PlannerTools.AskUser)) return false;
        }
        return true;
    }

    private static QuestionOption Option(string value) => new(Label(value), null);

    private static string Label(string value) => value switch
    {
        "expression" => Lang.T("Ekspresi (=>)", "Expression body (=>)"),
        "block" => Lang.T("Blok dengan return", "Block with return"),
        "xunit" => "xUnit", "nunit" => "NUnit", "mstest" => "MSTest", "jest" => "Jest", "vitest" => "Vitest", "mocha" => "Mocha",
        _ => value
    };

    // Extra vetoes, not a classifier: passing these checks cannot make free-form questions eligible.
    private static bool Risk(string text) => TechnicalMemory.IsSensitive(text) || RiskTerms().IsMatch(text);

    [GeneratedRegex(@"database|\bdb\b|sql|schema|skema|production|produksi|\bprod\b|deploy|commit|push|pull request|merge request|branch|git\b|destruct|remove|purge|drop\b|reset|hilangkan|buang|musnah|business|bisnis|aturan|rules?\b|wiki|memory|memori|conflict|konflik|bertentangan|trade[ -]?off|kompromi|performance|kinerja|latency|biaya|\bcost\b|install|pasang|grant|permission|approval|allow\b|setujui|\b(?:vs|versus|atau|or)\b|\?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RiskTerms();
}
