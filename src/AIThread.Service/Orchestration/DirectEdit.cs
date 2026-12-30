using System.Text.RegularExpressions;
using AIThread.Common.Localization;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

internal static partial class DirectEdit
{
    internal const int MaxFiles = 10;
    internal const int MaxSourceBytes = 40_000;
    internal const int MaxRequestChars = 6_000;

    internal static ThreadPlan? TryPlan(PlannerInput input, bool documentationOnly, IReadOnlyList<string> priorDocumentationFiles)
    {
        var request = input.Request;
        if (request.Prompt.Length > MaxRequestChars || request.Images is { Count: > 0 } || request.ReplyFiles is not null
            || input.Impact is not null || input.AutoTesting && !documentationOnly
            || NeedsPlanning().IsMatch(DirectOnlyConstraints().Replace(request.Prompt, string.Empty)) || FileOutsideProject().IsMatch(request.Prompt)
            || !RequestText.IsEdit(RequestText.FirstLine(request.Prompt)) && !(documentationOnly && DocumentationEdit.IsFollowUp(request.Prompt))) return null;

        // Resolved symbols and speculative code-map matches are not write targets. Use named paths, or the last
        // completed documentation edit of this session when the developer explicitly asks to edit those comments again.
        IReadOnlyList<string> paths = FileName().Matches(request.Prompt).Select(match => match.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxFiles + 1).ToArray();
        if (paths.Count == 0 && documentationOnly) paths = priorDocumentationFiles;
        if (paths.Count == 0 || paths.Count > (documentationOnly ? MaxFiles : 1)) return null;
        // A verb and a filename alone do not specify an edit. A named member needs the planner's caller check.
        if (!documentationOnly && (input.FocusedMember is not null || Vague().IsMatch(FileName().Replace(request.Prompt, "")))) return null;
        var copyOnly = !documentationOnly && CopyEdit().IsMatch(request.Prompt);

        var targets = new List<string>(paths.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = MaxSourceBytes;
        foreach (var path in paths)
        {
            if (!input.Scope.TryResolve(path, out var full, out _) || !File.Exists(full) || !CallSiteSearch.IsReadable(input.Scope, full)
                || !WorkflowPaths.IsDirectFile(path, copyOnly) || documentationOnly && !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return null;
            var relative = input.Scope.ToRelative(full);
            if (!seen.Add(relative)) continue;
            targets.Add(relative);
            try
            {
                var size = new FileInfo(full).Length;
                if (size > remaining || TextFileIo.LooksBinary(full)) return null;
                remaining -= (int)size;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        var plan = new ThreadPlan
        {
            Direct = true,
            Summary = Lang.T("Edit langsung pada berkas yang ditentukan.", "Direct edit of the specified files."),
            Test = input.AutoTesting ? new TestPlan { Notes = Lang.T("Hanya komentar dan region C#.", "Only C# comments and regions.") } : null,
            Tasks = targets.Select((file, index) => new PlanTask
            {
                Id = $"T{index + 1}", File = file, Batch = "direct-edit",
                Title = documentationOnly ? "Edit comments and regions" : "Apply the developer's edit",
                Instruction = documentationOnly
                    ? "Apply the developer request to this file. Change only C# comments, #region, #endregion and whitespace. Keep terms and analogies consistent across the targets. If already correct, provide an unchanged SEARCH/REPLACE block."
                    : copyOnly ? "Change only the requested wording in this file. Keep bindings, markup, identifiers, handlers and behavior intact. Report any ambiguity instead of guessing."
                    : "Apply the developer request to this file only. Use only its supplied content and the developer context. If it requires other files or missing context, do not guess; report what is missing instead of editing."
            }).ToList()
        };
        return PlanValidator.Validate(plan, input.Scope, requireTest: input.AutoTesting).Count == 0 ? plan : null;
    }

    [GeneratedRegex(@"^(?:(?:please|tolong|coba|langsung|bisa|dapatkah|can you|could you|kamu)\s+)*\w+\b(?:\W|\b(?:file|berkas|di|in|the|ini)\b)*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Vague();

    [GeneratedRegex(@"\b(?:typo|spelling|wording|label|salah ketik|ejaan|teks tombol|button text)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyEdit();

    [GeneratedRegex(@"(?:[\w.\-]+[/\\])*[\w\-]+(?:\.[\w\-]+)*\.(?:cs|vb|fs|js|jsx|mjs|cjs|ts|tsx|vue|svelte|py|java|kt|go|rb|php|rs|sql|json|ya?ml|md|txt|css|html|cshtml|razor|csproj|slnx?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileName();

    [GeneratedRegex("(?:^|[\\s`'\"(])(?:\\.\\.[/\\\\]|[a-z]:[/\\\\]|[/\\\\])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileOutsideProject();

    [GeneratedRegex(@"\b(?:do not|don't|jangan|tanpa)\s+(?:(?:install dependencies|use the network from tools|commit|push|publish|deploy)(?:\s*,\s*|\s+(?:or|and|atau|dan)\s+|\s*,\s*(?:or|and|atau|dan)\s+))*?(?:install dependencies|use the network from tools|commit|push|publish|deploy)\b(?=[.!?;]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DirectOnlyConstraints();

    [GeneratedRegex(@"https?://|\b(?:commit|push|publish|deploy|migrasi|migration|refactor|rename|move|extract|delete|remove|review|analys[ei]|analy[sz]e|test|tests|testing|tes|pengujian|build|curl|database|security|authentication|authorization|lint|format|compile|hapus|pindah|baca|analisa|analisis|telusuri|uji|kompilasi|keamanan|otorisasi|autentikasi|buat\s+file|file\s+baru|new\s+file|other\s+files?|file\s+lain|lintas\s+(?:proyek|file)|across\s+(?:projects?|files?))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NeedsPlanning();
}
