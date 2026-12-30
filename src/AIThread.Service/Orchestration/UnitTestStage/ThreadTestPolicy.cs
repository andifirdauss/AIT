using System.Text.RegularExpressions;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.UnitTests;
using AIThread.Service.Verification;
using AIThread.Service.Workspace.Commands;
using WorkspaceCommandLine = AIThread.Service.Workspace.Commands.CommandLine;

namespace AIThread.Service.Orchestration;

// The current developer turn controls testing; quoted/history/system text does not change project settings.
internal static class ThreadTestPolicy
{
    internal const string Skipped = "Tests were explicitly skipped for this request. Do not run tests via another tool.";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private const string Tests = @"(?:(?:any|the|all)\s+)?(?:(?:unit|integration|automated)\s+)?(?:tests?|testing|tes|pengujian)";
    private static readonly Regex SkipDirective = new(
        @"(?:^|[\s.!?;:])(?:(?:do\s+not|don['’]t|never)\s+(?:run|execute)\s+" + Tests +
        @"|(?:skip|without)\s+" + Tests +
        @"|(?:jangan|tidak\s+usah|tak\s+usah|nggak\s+usah|gak\s+perlu|tidak\s+perlu)\s+(?:(?:jalankan|menjalankan|jalanin|lakukan|melakukan)\s+)?(?:unit\s+)?(?:tes|tests?|testing|pengujian)" +
        @"|(?:lewati|tanpa)\s+(?:unit\s+)?(?:tes|tests?|testing|pengujian))\b" +
        @"|(?:^|[\s.!?;:])no\s+" + Tests + @"(?:\s+(?:for\s+(?:this\s+)?(?:request|turn)|this\s+time))?\s*(?:[.!?;,]|$)", Options);
    private static readonly Regex Quoted = new("`[^`]*`|\"[^\"]*\"|(?:^|\\s)'[^'\\r\\n]*'|(?m:^\\s*>[^\\r\\n]*)", Options);
    private static readonly Regex RequireTests = new(@"\b(?:(?:do\s+not|don['’]t|never)\s+skip|jangan\s+lewati)\s+" + Tests + @"\b", Options);

    internal static bool Skip(string prompt)
    {
        if (!SkipDirective.IsMatch(prompt)) return false;
        var text = Quoted.Replace(prompt, " ");
        return SkipDirective.IsMatch(RequireTests.Replace(text, " "));
    }

    // Recognize test invocations to honor an explicit bypass. This is not used to allow any command.
    internal static bool IsTestCommand(string command) => WorkspaceCommandLine.Parse(command).Segments.Any(IsTest);

    private static bool IsTest(IReadOnlyList<CommandWord> words)
    {
        if (words.Count == 0) return false;
        var program = words[0].Text.Replace('\\', '/').Split('/')[^1].ToLowerInvariant();
        if (program.EndsWith(".exe") || program.EndsWith(".cmd") || program.EndsWith(".bat")) program = program[..^4];
        var action = words.Count > 1 ? words[1].Text : string.Empty;
        var script = words.Count > 2 ? words[2].Text : string.Empty;
        return program switch
        {
            "npm" or "pnpm" or "yarn" or "bun" => TestScript(action) || (action is "run" or "run-script") && TestScript(script),
            "dotnet" => action is "test" or "vstest",
            "go" or "cargo" or "mvn" or "mvnw" or "gradle" or "gradlew" or "composer" => action is "test" or "verify",
            "node" => words.Skip(1).Any(w => w.Text is "--test"),
            "python" or "python3" or "py" => action == "-m" && script is "pytest" or "unittest",
            "npx" => action is "pytest" or "vitest" or "jest" or "mocha" || action == "playwright" && script == "test",
            "playwright" => action == "test",
            "pytest" or "phpunit" or "vstest.console" or "vitest" or "jest" or "mocha" => true,
            _ => false
        };
    }

    private static bool TestScript(string value) => value == "test" || value.StartsWith("test:", StringComparison.Ordinal);

    // Only the exact package test script AIT already runs as a whole. Flags, wrappers, other scripts and shell
    // syntax may mean something different; they retain the existing run_command permission path.
    internal static bool TryDeferCommand(UnitTestSession? session, string command, string workingDirectory)
    {
        if (session is null || !session.CanRun) return false;
        var parsed = WorkspaceCommandLine.Parse(command);
        if (parsed.Operator is not null || parsed.Segments.Count != 1) return false;
        var words = parsed.Segments[0];
        if (words.Count is < 2 or > 3 || words.Any(w => w.Quoted || w.Expands || w.Glob) ||
            words[0].Text != "npm" || words[^1].Text != "test" || words.Count == 3 && words[1].Text is not ("run" or "run-script")) return false;
        var comparer = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var directory = Path.TrimEndingDirectorySeparator(workingDirectory);
        var suites = session.Suites;
        if (!suites.Any(s => s.CanRun && s.Framework == TestSuite.Npm && string.Equals(s.Directory, directory, comparer))) return false;

        var found = false;
        foreach (var test in session.Present)
        {
            if (test.State != UnitTestState.Active || test.ProjectKey != session.Project.Key ||
                TestCommandResolver.SuiteFor(suites, session.Project.RootPath, test.TestFile) is not { Framework: TestSuite.Npm, CanRun: true } suite ||
                !string.Equals(suite.Directory, directory, comparer)) continue;
            session.Requested.TryAdd(test.Id, test.DisplayNumber);
            found = true;
        }
        return found;
    }

    internal static void ApplyRequestedTests(ThreadPlan plan, UnitTestSession? session)
    {
        if (plan.Tasks.Count != 0 || session is null || session.Requested.IsEmpty) return;
        var tests = plan.Tests ??= new PlanTests();
        if (!tests.Run.Contains(PlanTests.All, StringComparer.OrdinalIgnoreCase))
            tests.Run = tests.Run.Concat(session.Requested.Values.Order(StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static TestImpact.Selection IncludeRequested(UnitTestSession session, ThreadPlan plan, TestImpact.Selection selection)
    {
        if (session.Requested.IsEmpty) return selection;
        List<UnitTestCase>? extra = null;
        foreach (var test in session.Present)
        {
            if (!session.Requested.ContainsKey(test.Id) || test.State != UnitTestState.Active || session.Relevant.Contains(test.Id) ||
                plan.Tests?.DecisionFor(test.DisplayNumber)?.Decision == PlanTests.Obsolete) continue;
            session.Relevant.Add(test.Id);
            (extra ??= []).Add(test);
        }
        if (extra is null) return selection;
        var priority = new Dictionary<Guid, int>(selection.Priority);
        foreach (var test in extra) priority.TryAdd(test.Id, 3);
        return new TestImpact.Selection([.. selection.Tests, .. extra], priority, selection.Reason);
    }
}
