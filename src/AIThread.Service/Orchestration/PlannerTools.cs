using System.Collections.Immutable;
using System.Text.Json.Nodes;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

// OpenAI function definitions offered to the planner, and to the tools nodes it delegates tools to.
public static partial class PlannerTools
{
    public const string ListDirectory = "list_directory";
    public const string FindFiles = "find_files";
    public const string SearchText = "search_text";
    public const string FindSymbol = "find_symbol";
    public const string FindReferences = "find_references";
    public const string ReadFile = "read_file";
    public const string CodeOutline = "code_outline";
    public const string FunctionCalls = "function_calls";
    public const string FindCalls = "find_calls";
    public const string SearchMemory = "search_memory";
    public const string ReadMemory = "read_memory";
    public const string ReadThread = "read_thread";
    public const string GitStatus = "git_status";
    public const string GitDiff = "git_diff";
    public const string GitLog = "git_log";
    public const string GitShow = "git_show";
    public const string GitBlame = "git_blame";
    public const string RunBuild = "run_build";
    public const string RunTests = "run_tests";
    public const string RunCommand = "run_command";
    public const string StartProcess = "start_process";
    public const string ProcessOutput = "process_output";
    public const string StopProcess = "stop_process";
    public const string WebFetch = "web_fetch";
    public const string Investigate = "investigate";
    public const string AskUser = "ask_user";
    public const string SetModule = "set_module";
    public const string SubmitPlan = "submit_plan";
    public const string CommitTasks = "commit_tasks";

    // Ends a tools node's investigation (a reply without tool calls does too).
    public const string ReportFindings = "report_findings";

    // Tools a planner can hand to a tools node (PlannerToolDelegation), in the order they are offered. run_command is
    // shared rather than handed over: the tools node runs only what needs no new permission, the planner keeps it.
    public static readonly ImmutableArray<string> Delegable =
        [ListDirectory, FindFiles, SearchText, FindSymbol, FindReferences, ReadFile, SearchMemory, ReadMemory, ReadThread, GitStatus, GitDiff, GitLog, GitShow, GitBlame, RunBuild, RunCommand, WebFetch];

    // Read-only git (GitTools), offered only when the project lives in a git repository.
    public static readonly ImmutableArray<string> Git = [GitStatus, GitDiff, GitLog, GitShow, GitBlame];

    // The skeleton of the code (CodeSkeletonTools): small output, so the planner always keeps them, and a tools node
    // that reads files gets them too, to read only the lines it needs.
    public static readonly ImmutableArray<string> Skeleton = [CodeOutline, FunctionCalls, FindCalls];

    // Background processes (BackgroundProcesses): offered with run_command, never delegated (start_process may pause).
    public static readonly ImmutableArray<string> Processes = [StartProcess, ProcessOutput, StopProcess];


    // canBuild: build verification is enabled and the project has a build command AIThread can run.
    // canAsk: the developer can answer a question (setting on, and the prompt came from a session that can reply).
    // groups: tools delegated to tools nodes; the planner loses them and gets investigate instead.
    // canTest: Auto Testing is on, so submit_plan asks for the test section.
    // canGit: the project lives in a git repository (GitTools.IsRepository).
    // unitTests: the project has a unit test catalog: the tests section of submit_plan, and run_tests unless canRunTests
    // is false (no test project yet). The list stays the same for the whole planner run so the provider's prompt cache
    // keeps matching.
    // canCommand: run_command is on in the settings. canPublish: commit/push is on and the project is a git repository,
    // so submit_plan offers its publish section. canFetch: web_fetch is on in the settings. databases: the project has
    // databases (list/describe/query); canChangeDatabase: one of them allows changes (change_database). directRead: the
    // planner keeps its delegated tools next to investigate. canCommit: commit_tasks is offered (PlanStream); earlyExecution:
    // committed tasks run while the planner goes on.
    public static JsonArray All(bool canBuild = false, bool canAsk = false, IReadOnlyList<ToolsNodeGroup>? groups = null, bool canTest = false, bool canGit = false,
        bool unitTests = false, bool canRunTests = true, bool canCommand = false, bool canPublish = false, bool canFetch = false, bool databases = false,
        bool canChangeDatabase = false, bool directRead = false, bool canCommit = false, bool earlyExecution = false)
    {
        var delegated = directRead ? [] : groups?.SelectMany(g => g.Tools).ToHashSet() ?? [];
        var tools = new JsonArray();
        foreach (var name in Delegable)
        {
            // run_command comes below, whether delegated or not: only the planner can ask the developer's permission.
            if (name == RunCommand || delegated.Contains(name) || !Offered(name, canBuild, canGit, canFetch: canFetch)) continue;
            tools.Add(Definition(name));
        }
        foreach (var name in Skeleton) tools.Add(Definition(name));
        if (unitTests && canRunTests) tools.Add(RunTestsDefinition());
        if (canCommand) tools.Add(RunCommandDefinition());
        if (canCommand) foreach (var definition in ProcessDefinitions()) tools.Add(definition);
        if (databases) foreach (var definition in DatabaseDefinitions(canChangeDatabase)) tools.Add(definition);
        tools.Add(SetModuleDefinition());
        if (groups is { Count: > 0 }) tools.Add(InvestigateDefinition(groups));
        if (canAsk) tools.Add(AskUserDefinition());
        if (canCommit) tools.Add(CommitTasksDefinition(earlyExecution));
        tools.Add(SubmitPlanDefinition(canTest, unitTests, canPublish, canCommit));
        return tools;
    }

    public static JsonArray SubmitOnly(bool canTest = false, bool unitTests = false, bool canPublish = false, bool canCommit = false) =>
        [SubmitPlanDefinition(canTest, unitTests, canPublish, canCommit)];

    // Whether a delegable tool can run for this project, for the planner and for its tools nodes alike. canCommand:
    // run_command is on in the settings. canFetch: web_fetch is on in the settings.
    public static bool Offered(string name, bool canBuild, bool canGit, bool canCommand = false, bool canFetch = false) => name switch
    {
        RunBuild => canBuild,
        RunCommand => canCommand,
        WebFetch => canFetch,
        _ => canGit || !Git.Contains(name)
    };

    // The tools one tools node may run: those delegated to it, plus the skeleton tools when it reads files.
    public static IReadOnlyList<string> ToolsNodeTools(IEnumerable<string> delegated)
    {
        var wanted = delegated.ToHashSet();
        var names = Delegable.Where(wanted.Contains).ToList();
        if (wanted.Contains(ReadFile)) names.AddRange(Skeleton);
        return names;
    }

    // The tools of one tools node, plus report_findings.
    public static JsonArray ForToolsNode(IEnumerable<string> tools)
    {
        var result = new JsonArray();
        foreach (var name in ToolsNodeTools(tools)) result.Add(Definition(name));
        result.Add(ReportFindingsDefinition());
        return result;
    }

    public static JsonArray ReportOnly() => [ReportFindingsDefinition()];

    // A new object on every call: a JsonNode can only belong to one array.
    private static JsonObject Definition(string name) => name switch
    {
        ListDirectory => ChatMessages.Function(ListDirectory,
            "List files and folders under a directory (build output, VCS and third-party folders are hidden).",
            Schema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Directory relative to the project root, or an absolute path anywhere on this machine to look outside the project (read-only). Use \".\" for the root." },
                "depth": { "type": "integer", "description": "How many levels to expand (1-4). Default 2." }
              },
              "required": ["path"]
            }
            """)),
        FindFiles => ChatMessages.Function(FindFiles,
            "Find files by glob pattern, e.g. \"**/*User*.cs\", \"src/**/Views/User/*.cshtml\", \"*.sql\".",
            Schema("""
            {
              "type": "object",
              "properties": {
                "pattern": { "type": "string", "description": "Glob pattern relative to the project root (relative to the given path when that is outside the project)." },
                "path": { "type": "string", "description": "Optional directory to search in (default: the project root). May be an absolute path outside the project (read-only)." }
              },
              "required": ["pattern"]
            }
            """)),
        SearchText => ChatMessages.Function(SearchText,
            "Search file contents (case-insensitive). Returns path:line: text for each match.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "Text to search for, or a regular expression when regex is true." },
                "glob": { "type": "string", "description": "Optional glob limiting which files are searched, e.g. \"**/*.js\"." },
                "regex": { "type": "boolean", "description": "Treat query as a .NET regular expression." },
                "wide": { "type": "boolean", "description": "Opt into the machine's wide literal search engine when looking for sparse matches across many files. Ignored for .NET regex searches." },
                "path": { "type": "string", "description": "Optional directory to search in (default: the project root). May be an absolute path outside the project (read-only)." }
              },
              "required": ["query"]
            }
            """)),
        FindSymbol => ChatMessages.Function(FindSymbol,
            "Find where a symbol is declared (class, interface, method, property, field, enum, function, ...). Uses syntax parsers for C# and JavaScript and supports TypeScript signatures when enabled. Returns path:line: kind signature (in Type).",
            Schema("""
            {
              "type": "object",
              "properties": {
                "name": { "type": "string", "description": "Identifier, or Type.Member to restrict to members of one type, e.g. \"UserService\" or \"UserService.Save\". Case-sensitive." },
                "kind": { "type": "string", "description": "Optional filter: type, class, struct, record, interface, enum, delegate, method, constructor, property, field, event, enum member, local function, function, variable, type alias." },
                "path": { "type": "string", "description": "Optional directory to search in (default: the project root). May be an absolute path outside the project (read-only)." }
              },
              "required": ["name"]
            }
            """)),
        FindReferences => ChatMessages.Function(FindReferences,
            "Find references to a C# symbol by its declaration file and exact identifier position when a trusted solution is configured. Otherwise finds occurrences by name, including same-named symbols. Use the name as a fallback; declaration lines in name matches are marked [declaration].",
            Schema("""
            {
              "type": "object",
              "properties": {
                "name": { "type": "string", "description": "Identifier to find (for Type.Member only the member name is used)." },
                "declarationPath": { "type": "string", "description": "Path to the C# file that declares the intended symbol." },
                "line": { "type": "integer", "description": "1-based declaration line." },
                "column": { "type": "integer", "description": "1-based UTF-16 column inside the declared identifier (the first character is safest)." },
                "path": { "type": "string", "description": "Optional directory to search in (default: the project root). May be an absolute path outside the project (read-only)." }
              },
              "required": ["name"]
            }
            """)),
        ReadFile => ChatMessages.Function(ReadFile,
            "Read a file with line numbers (max 600 lines per call; use startLine/endLine for large files). Documents (.pdf, .docx, .xlsx, .pptx, .ipynb, .odt, .ods) are returned as extracted text with page/sheet/slide/cell headers.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "File path relative to the project root, or an absolute path anywhere on this machine to read a file outside the project." },
                "startLine": { "type": "integer", "description": "First line to read (1-based)." },
                "endLine": { "type": "integer", "description": "Last line to read (inclusive)." }
              },
              "required": ["path"]
            }
            """)),
        CodeOutline => ChatMessages.Function(CodeOutline,
            "The skeleton of code without its bodies: types, members and functions with their line ranges and signatures (C#, PHP, JavaScript/TypeScript, Python, Java, Kotlin). Call it before read_file on a file you do not know yet, then read only the line ranges you need. A file gives every declaration with startLine-endLine; a folder (\".\" = the whole project) gives one line per file with its types and functions; name alone finds a class in the whole project (all files of a partial class). Members marked [calls: N] have recorded calls: see function_calls.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "A file or folder relative to the project root (a file may also be an absolute path outside the project, read-only)." },
                "name": { "type": "string", "description": "Optional class or type name, e.g. \"UserService\" or \"OrderBL.Line\": without path it is looked up in the whole project; with a file path only that type is shown." }
              }
            }
            """)),
        FunctionCalls => ChatMessages.Function(FunctionCalls,
            "What a function or method calls and what calls it, as recorded by AIT for code read or changed earlier: each call with its line and where it is declared (functions, methods, HTTP endpoints → controller actions, views, SQL). Use it to follow a feature from the screen to the database without reading every file on the way. Unrecorded calls are queued. For live, deterministic caller locations in C#, JavaScript, or TypeScript use find_calls.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "File relative to the project root." },
                "name": { "type": "string", "description": "Function or method name, or Type.Member, e.g. \"p_InitForm\" or \"UserService.Save\"." }
              },
              "required": ["path", "name"]
            }
            """)),
        FindCalls => ChatMessages.Function(FindCalls,
            "Find direct call sites in current C#, JavaScript and TypeScript code without a model scan. For exact C# binding, pass a method declaration file and the UTF-16 position of its identifier; this requires a trusted solution. Otherwise returns syntax candidates by callee name, which may target other symbols. Use find_references for non-call uses, and function_calls for previously recorded outgoing calls or cross-layer links.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "name": { "type": "string", "description": "Callee identifier, e.g. SaveAsync. Type.Member is accepted; syntax matching uses the member name only." },
                "path": { "type": "string", "description": "Optional file or folder to search within the project (defaults to project root)." },
                "declarationPath": { "type": "string", "description": "Optional C# method declaration file within the project. Pass with line and column for semantic binding." },
                "line": { "type": "integer", "description": "1-based declaration line." },
                "column": { "type": "integer", "description": "1-based UTF-16 column within the declared method identifier." }
              },
              "required": ["name"]
            }
            """)),
        SearchMemory => ChatMessages.Function(SearchMemory,
            "Search memory (the project's change log, reusable knowledge and the project's business wiki pages) in two layers: module (optionally layer and kind) narrows the list, keywords rank inside it. Returns ids and labels only (change entries with their date and title). Use it for the history beyond the module memory in the brief, e.g. kind \"Change\" with keywords for earlier changes of a feature. Without a module, the modules named in the keywords are used, else all memories are ranked by keywords.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "module": { "type": "string", "description": "Module from the memory map or the code map, e.g. \"User\"." },
                "layer": { "type": "string", "enum": ["UI", "Entry", "Logic", "Data", "Infra", "Test"], "description": "Optional: only memories about this layer." },
                "kind": { "type": "string", "enum": ["Change", "Summary", "RepoBaseline", "Lesson", "Pitfall", "Rule", "Flow", "Convention", "Architecture", "Pattern"], "description": "Optional: only memories of this kind. Change = one entry of the change log; Summary = the current state of a module; RepoBaseline = observations from a local Git snapshot, not proof of deployment; Lesson = a regression and repair checked by the same test, not a permanent rule; the others are older facts and knowledge memory." },
                "keywords": { "type": "array", "items": { "type": "string" }, "description": "Search terms: entities, fields, identifiers, in English and in the developer's words, e.g. [\"Description\", \"Deskripsi\", \"UserValidator\"]." },
                "query": { "type": "string", "description": "Free text instead of keywords." }
              }
            }
            """)),
        ReadMemory => ChatMessages.Function(ReadMemory,
            "Read memories by id. Omit environment to read the cross-branch working wiki. Set it only for an explicit ref-specific question; the result concerns Git, not deployment.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "ids": { "type": "array", "items": { "type": "string" }, "description": "Memory ids from the index or search_memory." },
                "environment": { "type": "string", "description": "Optional. Omitted or blank reads the working wiki. A nonblank environment name, remote branch, ref, or production reads only that target's business pages, with no fallback." }
              },
              "required": ["ids"]
            }
            """)),
        ReadThread => ChatMessages.Function(ReadThread,
            "Read the full record of an earlier turn of this conversation: request, plan, tasks with their results and the reply. Thread ids appear in the \"Session so far\" section of the brief.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "id": { "type": "string", "description": "Thread id, e.g. \"3f2a1b9c\"." }
              },
              "required": ["id"]
            }
            """)),
        GitStatus => ChatMessages.Function(GitStatus,
            "Show the uncommitted changes of the git repository: the current branch (ahead/behind its upstream) and every staged, modified and untracked file. Use it when the developer refers to their current, recent or uncommitted changes, then git_diff to see them.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Optional file or folder to limit it to, relative to the project root (an absolute path outside the project checks that repository)." }
              }
            }
            """)),
        GitDiff => ChatMessages.Function(GitDiff,
            "Show changes as a unified diff. By default everything not committed yet (staged and not staged) against HEAD; staged: only what is staged; base: compare with another commit or branch instead, or a range such as \"main...HEAD\" (what the current branch changed since it left main). Use stat first when you do not know how large the change is. Untracked files are not in a diff: git_status lists them.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Optional file or folder to limit the diff to, relative to the project root." },
                "base": { "type": "string", "description": "Optional commit, branch, tag or range to compare with, e.g. \"main\", \"HEAD~3\", \"a1b2c3d\", \"main...HEAD\". Default: HEAD." },
                "staged": { "type": "boolean", "description": "Only the staged changes (the index) instead of the working tree." },
                "stat": { "type": "boolean", "description": "Only the changed files with their added/removed line counts." }
              }
            }
            """)),
        GitLog => ChatMessages.Function(GitLog,
            "List commits, newest first: short hash, date, author and subject. Narrow it with path (the history of a file or folder, renames followed), revision, query (words in the message) or change (commits that added or removed a text such as a function name, to find when it appeared or disappeared).",
            Schema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Optional file or folder, relative to the project root." },
                "revision": { "type": "string", "description": "Optional branch, tag, commit or range, e.g. \"main\", \"main..HEAD\" (commits on the current branch that main does not have). Default: the current branch." },
                "limit": { "type": "integer", "description": "How many commits (1-100). Default 20." },
                "query": { "type": "string", "description": "Only commits whose message contains this text (case-insensitive)." },
                "change": { "type": "string", "description": "Only commits that added or removed this exact text in the code." },
                "files": { "type": "boolean", "description": "Also list the files each commit changed (A added, M modified, D deleted, R renamed)." }
              }
            }
            """)),
        GitShow => ChatMessages.Function(GitShow,
            "Show one commit: author, date, full message, the changed files and the diff.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "commit": { "type": "string", "description": "Commit hash, branch or tag, e.g. \"a1b2c3d\" or \"HEAD~1\"." },
                "path": { "type": "string", "description": "Optional file or folder to limit the diff to, relative to the project root." },
                "stat": { "type": "boolean", "description": "Only the message and the changed files, without the diff." }
              },
              "required": ["commit"]
            }
            """)),
        GitBlame => ChatMessages.Function(GitBlame,
            $"Show, for each line of a file, the commit, author and date that last changed it (lines not committed yet show 00000000 Not Committed Yet). Max {GitTools.MaxBlameLines} lines per call: give the range around the code in question, then git_show the commit to see why it changed.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "File path relative to the project root." },
                "startLine": { "type": "integer", "description": "First line (1-based)." },
                "endLine": { "type": "integer", "description": "Last line (inclusive)." }
              },
              "required": ["path"]
            }
            """)),
        RunBuild => RunBuildDefinition(),
        RunCommand => ToolsNodeCommandDefinition(),
        WebFetch => WebFetchDefinition(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown planner tool.")
    };

    private static JsonObject RunBuildDefinition() =>
        ChatMessages.Function(RunBuild,
            "Build the project with its standard build command (e.g. dotnet build of the solution) and return the result with every error as file(line,col): code: message. Use it when the developer asks to build or to fix build errors, or to see the current errors before planning fixes. Takes seconds to minutes; never call it in parallel with itself.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "target": { "type": "string", "description": "Optional solution, project or manifest file (or its folder) relative to the project root, e.g. \"src/Api/Api.csproj\". Default: the main solution or project." }
              }
            }
            """));

    private static JsonObject WebFetchDefinition() =>
        ChatMessages.Function(WebFetch,
            "Read a web page or API response over HTTP GET: HTML comes back as Markdown text, JSON indented. Use it to read library or API documentation the code depends on, or to see what an endpoint really returns (the app on localhost, or an outside API the developer wants explored). localhost runs at once; another host pauses the thread until the developer allows that host, so fetch outside pages only when the request needs them. Never use it to send data.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "url": { "type": "string", "description": "Absolute http(s) URL, e.g. \"http://localhost:5000/api/users/1\" or \"https://learn.microsoft.com/en-us/ef/core/querying/\"." },
                "reason": { "type": "string", "description": "One sentence, in the developer's language: why this page (shown when the developer is asked to allow the host)." },
                "max_chars": { "type": "integer", "description": "Optional cap on the text returned (1000-24000). Default 24000." }
              },
              "required": ["url"]
            }
            """));

    private static JsonObject RunCommandDefinition() =>
        ChatMessages.Function(RunCommand,
            "Run a shell command (bash; forward slashes in paths) and get its output and exit code. For checks that only read: curl GET/HEAD to see the shape of an API response (the app on localhost, or an outside API the developer wants explored), git reads, listing or printing files, tool versions (dotnet --info, node -v, npm ls). Such commands run at once. A curl to another host, or any command that may change something (POST/PUT/DELETE, writing files, installs, migrations, git commit/checkout, ...), pauses the thread until the developer allows it; ask only when the request needs it. One command per call (a plain pipe is fine): ';', '&&', '||' or a redirect always pauses for permission, so make separate calls instead. To look for files or text use list_directory, find_files or search_text, not this. Credential files are refused. Never start a long-running server here (that is start_process); never call it in parallel with itself.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "command": { "type": "string", "description": "The command line, e.g. \"curl -s http://localhost:5000/api/users/1\" or \"curl -s https://api.example.com/v1/items | jq .\"." },
                "cwd": { "type": "string", "description": "Optional working directory relative to the project root or absolute. Default: the project root." },
                "reason": { "type": "string", "description": "One sentence, in the developer's language: why this command (shown when the developer is asked to allow it)." },
                "output_files": { "type": "array", "maxItems": 20, "items": { "type": "string" }, "description": "For a command generating deliverables (e.g. xlsx, sql, csv, md), always declare their exact project-root-relative paths here so AIT can back up created or changed files locally. No globs, directories, inputs, credentials, intermediate files or build caches. Omit for checks." }
              },
              "required": ["command", "reason"]
            }
            """));

    // run_command of a tools node: it cannot pause for the developer, so only commands that need no new permission run.
    private static JsonObject ToolsNodeCommandDefinition() =>
        ChatMessages.Function(RunCommand,
            "Run a read-only shell command (bash; forward slashes in paths) and get its output and exit code: curl GET/HEAD to the app on localhost to see the shape of an API response, git reads, listing or printing files, tool versions (dotnet --info, node -v, npm ls). A command that may change something, or a call to another host, is refused unless the developer already allowed it: name it in report_findings so the planner can run it. One command per call (a plain pipe is fine): ';', '&&', '||' or a redirect is refused, so make separate calls. To look for files or text use list_directory, find_files or search_text. Credential files are refused. Never call it in parallel with itself.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "command": { "type": "string", "description": "The command line, e.g. \"curl -s http://localhost:5000/api/users/1 | jq .\"." },
                "cwd": { "type": "string", "description": "Optional working directory relative to the project root or absolute. Default: the project root." },
                "reason": { "type": "string", "description": "One short sentence: why this command." }
              },
              "required": ["command"]
            }
            """));

    private static IEnumerable<JsonObject> ProcessDefinitions() =>
    [
        ChatMessages.Function(StartProcess,
            "Start a command that keeps running in the background — a dev server (npm run dev, dotnet run, php artisan serve) or a watcher — when the investigation needs it running, e.g. to curl the app with run_command afterwards. Waits until wait_for_url answers, wait_for_text shows in the output, or wait_seconds pass, then returns the process id and its output so far. Always pauses the thread for the developer's permission unless they allowed this command before. At most 3 per thread; AIT stops them when the thread ends, but stop each with stop_process as soon as you are done. Never use it for a command that finishes by itself (use run_command).",
            Schema("""
            {
              "type": "object",
              "properties": {
                "command": { "type": "string", "description": "The command line, e.g. \"npm run dev\" or \"dotnet run --project src/Api --urls http://localhost:5099\"." },
                "cwd": { "type": "string", "description": "Optional working directory relative to the project root or absolute. Default: the project root." },
                "reason": { "type": "string", "description": "One sentence, in the developer's language: why this process (shown when the developer is asked to allow it)." },
                "wait_for_url": { "type": "string", "description": "Optional http://localhost URL to wait for: ready as soon as it answers with any status." },
                "wait_for_text": { "type": "string", "description": "Optional text to wait for in the output (case-insensitive), e.g. \"Now listening on\"." },
                "wait_seconds": { "type": "integer", "description": "How long to wait at most (1-120). Default: 60 with wait_for_url or wait_for_text, otherwise 5." }
              },
              "required": ["command", "reason"]
            }
            """)),
        ChatMessages.Function(ProcessOutput,
            "Read the latest output of a background process started with start_process, and whether it still runs.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "id": { "type": "string", "description": "The process id from start_process, e.g. \"p1\"." },
                "tail_lines": { "type": "integer", "description": "How many of the last lines to return (1-500). Default 100." }
              },
              "required": ["id"]
            }
            """)),
        ChatMessages.Function(StopProcess,
            "Stop a background process started with start_process (with everything it started) and get its last output.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "id": { "type": "string", "description": "The process id from start_process, e.g. \"p1\"." }
              },
              "required": ["id"]
            }
            """))
    ];

    private static JsonObject RunTestsDefinition() =>
        ChatMessages.Function(RunTests,
            "Run unit tests of the project's catalog and get their results: passed, failed with the message, skipped with the reason. Give test numbers from the brief (\"UT-0012\"), a test file, or all. Use it only when the request is about tests. Takes seconds to minutes; never call it in parallel with itself.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "tests": { "type": "array", "items": { "type": "string" }, "description": "Test numbers, e.g. [\"UT-0012\", \"UT-0015\"]." },
                "file": { "type": "string", "description": "A test file relative to the project root: runs its registered tests." },
                "all": { "type": "boolean", "description": "Every active test of the catalog." }
              }
            }
            """));

    // agent is only asked for when there is a choice; its enum is the keys of the groups.
    private static JsonObject InvestigateDefinition(IReadOnlyList<ToolsNodeGroup> groups)
    {
        var holders = groups.Count == 1
            ? $"The sub agent holds: {string.Join(", ", groups[0].Tools)}."
            : "Sub agents: " + string.Join("; ", groups.Select(g => $"\"{g.Key}\" holds {string.Join(", ", g.Tools)}")) + ".";
        var properties = new JsonObject
        {
            ["question"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "One precise, self-contained question: what to find, what you already know (paths, names) and what exactly you need back, e.g. \"the line range of method Save in src/UserService.cs and its full signature\" or \"every caller of IUserService.Save with path:line\". Ask for verbatim code when you will put it in a contract, a focus range or an instruction."
            }
        };
        properties["lookup"] = Schema("""
            {
              "type": "object",
              "description": "Optional exact lookup instead of a model turn: one short file range, literal search in a known folder, or a named symbol/reference lookup. Omit for open-ended investigations.",
              "properties": {
                "tool": { "type": "string", "enum": ["read_file", "search_text", "find_symbol", "find_references"] },
                "args": { "type": "object", "description": "Arguments in the named tool's format. For read_file give path, startLine and endLine (at most 80 lines). For search_text restrict path; no regex or wide search." }
              },
              "required": ["tool", "args"]
            }
            """);
        var required = new JsonArray { "question" };
        if (groups.Count > 1)
        {
            properties["agent"] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(groups.Select(g => (JsonNode)g.Key).ToArray()),
                ["description"] = "The sub agent that holds the tools the question needs."
            };
            // A typed lookup may omit agent: it goes to the configured holder of that capability.
        }

        return ChatMessages.Function(Investigate,
            "Delegate a read-only investigation to a cheaper sub agent. It runs the tools itself, as many steps as needed, and returns only its findings (path:line ranges and facts), plus the line ranges you need as exact text copied by AIT from the files (\"Exact excerpts\"), so raw tool output never fills your context. Ask for code by range, never for the sub agent to write it out. " +
            $"Use lookup for a bounded task with known arguments; give agent for open-ended questions when there is a choice. {holders} Several investigate calls in one turn run in parallel; give each its own area and files so they do not read the same code.",
            new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required });
    }

    private static JsonObject SetModuleDefinition() =>
        ChatMessages.Function(SetModule,
            "Correct the code map: the module (and optionally the layer) a file belongs to. Use it when the developer says so (\"treat UserBL as module Account\") or when the code clearly shows the map is wrong. It is remembered for every later thread and never overwritten automatically.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "File path relative to the project root, or a class/file name such as \"UserBL\"." },
                "module": { "type": "string", "description": "Module name, an existing one from the memory map when it fits." },
                "layer": { "type": "string", "enum": ["UI", "Entry", "Logic", "Data", "Infra", "Test"] }
              },
              "required": ["path", "module"]
            }
            """));

    private static JsonObject ReportFindingsDefinition() =>
        ChatMessages.Function(ReportFindings,
            "Finish the investigation and send your findings to the planner. Call it once, when you can answer the question (or know that the answer cannot be found).",
            Schema("""
            {
              "type": "object",
              "properties": {
                "findings": { "type": "string", "description": "The answer, short (usually under 1,500 characters, never over 4,000): one fact per line with path:startLine-endLine, and what could not be found. Never type code out here: put the lines the planner needs as exact text in excerpts." },
                "excerpts": {
                  "type": "array",
                  "description": "Code the planner needs as exact text (a file it will edit, a pattern to mirror, a signature, markup), by location only. AIT copies these lines from the files and attaches them to your findings, exact and with line numbers, so you never write them out. A whole file the planner asked for is one range. At most 8 ranges, 400 lines in all.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "path": { "type": "string", "description": "File path as the tools show it." },
                      "startLine": { "type": "integer" },
                      "endLine": { "type": "integer" }
                    },
                    "required": ["path", "startLine", "endLine"]
                  }
                }
              },
              "required": ["findings"]
            }
            """));

    private static JsonObject AskUserDefinition() =>
        ChatMessages.Function(AskUser,
            "Ask the developer one clarifying question and pause until they answer. Investigate first. Only for genuine ambiguity, risk or missing facts; never confirm a clear request. Exception: the project brief may enable exact Smart Question lookups for equivalent internal styles or reuse of the existing test library. A lookup is never approval or a business decision.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "question": { "type": "string", "description": "One specific question in the developer's language, with context. For a Smart Question lookup only, use the exact lookup ID instead of prose." },
                "evidence": { "type": "string", "description": "Smart Question only: one current project-relative source or manifest path as documented in the brief." },
                "recommended": { "type": "string", "enum": ["PascalCase", "camelCase", "snake_case", "expression", "block", "xunit", "nunit", "mstest", "jest", "vitest", "mocha"], "description": "Smart Question only: the existing convention or test library you verified. Omit options." },
                "options": {
                  "type": "array",
                  "description": "2-4 concrete answers, your recommended one first. The developer may also answer in their own words.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "label": { "type": "string", "description": "Short answer, in the developer's language." },
                      "description": { "type": "string", "description": "What choosing it means for the change." }
                    },
                    "required": ["label"]
                  }
                }
              },
              "required": ["question"]
            }
            """));

    // A batch has the task and contract shape of submit_plan, and no test, tests, publish or answer section.
    private static JsonObject CommitTasksDefinition(bool earlyExecution)
    {
        var schema = SubmitPlanSchema();
        var properties = schema["properties"]!.AsObject();
        properties.Remove("answer");
        properties["summary"] = Schema("""{ "type": "string", "description": "Required with the first batch: one or two sentences, in the developer's language, describing the whole change. Later batches may leave it out." }""");
        properties["contract"]!.AsObject()["description"] = "Names this batch shares with other tasks or files, new ones only: committed contract items are kept and can never change.";
        schema["required"] = new JsonArray("tasks");
        return ChatMessages.Function(CommitTasks,
            "Commit a batch of tasks that are final now, before the whole plan is ready: you read the code they change, their contract names are settled and no open question can change them. " +
            (earlyExecution
                ? "AIT validates the batch and starts executing it at once while you keep planning; you get the results of committed tasks before your next turns. "
                : "AIT validates the batch now and executes it with the final plan. ") +
            "Committed tasks and contract items are fixed. Use new task ids in every batch; dependsOn may name tasks of earlier batches. A later task on a file of a committed task runs after it. End with submit_plan as usual, with the remaining tasks only.",
            schema);
    }

    private static JsonObject SubmitPlanDefinition(bool canTest, bool unitTests, bool canPublish = false, bool canCommit = false)
    {
        var schema = SubmitPlanSchema();
        if (canPublish) schema["properties"]!.AsObject()["publish"] = PublishSchema();
        if (canTest)
        {
            schema["properties"]!.AsObject()["test"] = TestSchema();
            schema["required"]!.AsArray().Add("test");
        }
        if (unitTests) schema["properties"]!.AsObject()["tests"] = UnitTestsSchema();
        return ChatMessages.Function(SubmitPlan,
            "Submit the final plan. Call exactly once, after investigating. For requests that need no file change, send an empty tasks list and the full answer in \"answer\"." +
            (canCommit ? " After commit_tasks, send only the tasks not committed yet (an empty list when all are committed): committed tasks and contract items stay part of the plan." : string.Empty) +
            (canTest ? " When tasks change files, \"test\" tells the tester how to check the change on the running app." : string.Empty) +
            (unitTests ? " \"tests\" holds the decisions about registered unit tests and the new ones." : string.Empty) +
            (canPublish ? " \"publish\" only when the developer asked to commit or push." : string.Empty),
            schema);
    }

    private static JsonObject PublishSchema() => Schema("""
        {
          "type": "object",
          "description": "Only when the developer asked to commit, push, create a branch or open a pull request. AIT commits only the files this thread (or, with an empty task list, the earlier threads of this chat) wrote, after the change is verified, and asks the developer's permission first. Never force-pushes.",
          "properties": {
            "commit": { "type": "boolean" },
            "push": { "type": "boolean", "description": "Push the branch to its upstream (origin when it has none)." },
            "message": { "type": "string", "description": "The commit message, following the repository's convention (see git_log)." },
            "branch": { "type": "string", "description": "Only when the developer asked for a new branch: its name (e.g. feature/order-export, following the repository's branch names). AIT creates it from the current branch before the commit (the uncommitted changes move with it) and pushes it with its upstream set. Never an existing branch." },
            "pullRequest": {
              "type": "object",
              "description": "Only when the developer asked to open a pull/merge request; needs push. AIT opens it with the gh/glab CLI when installed, otherwise answers with the link to open it.",
              "properties": {
                "title": { "type": "string", "description": "Default: the first line of the commit message." },
                "body": { "type": "string", "description": "Markdown: what changed and why, in the developer's language." },
                "base": { "type": "string", "description": "The branch to merge into; leave it out for the remote's default branch." }
              }
            }
          }
        }
        """);

    private static JsonObject UnitTestsSchema() => Schema("""
        {
          "type": "object",
          "description": "Unit tests of the project's catalog. Leave it out when the change concerns no registered test and adds none.",
          "properties": {
            "decisions": {
              "type": "array",
              "description": "Registered tests the change concerns, when not simply kept.",
              "items": {
                "type": "object",
                "properties": {
                  "test": { "type": "string", "description": "Test number, e.g. \"UT-0012\"." },
                  "decision": { "type": "string", "enum": ["keep", "update", "obsolete"] },
                  "reason": { "type": "string", "description": "Required for update and obsolete: why, quoting the request. In the developer's language." }
                },
                "required": ["test", "decision"]
              }
            },
            "new": {
              "type": "array",
              "description": "New tests this plan writes (each needs a create or edit task for its file).",
              "items": {
                "type": "object",
                "properties": {
                  "title": { "type": "string", "description": "What it proves, in the developer's language." },
                  "purpose": { "type": "string", "description": "The rule or behaviour it guards." },
                  "scenario": { "type": "string", "description": "Given / when / then with concrete values." },
                  "file": { "type": "string", "description": "The test file, relative to the project root." },
                  "name": { "type": "string", "description": "The test as it will appear in the code: method name, or the it()/test() title." },
                  "targets": { "type": "array", "items": { "type": "string" }, "description": "Project files the test exercises." },
                  "requires": { "type": "array", "items": { "type": "string", "enum": ["database", "network", "config"] } }
                },
                "required": ["title", "scenario", "file", "name"]
              }
            },
            "run": { "type": "array", "items": { "type": "string" }, "description": "Only with an empty task list: the test numbers to run, or [\"all\"]." }
          }
        }
        """);

    private static JsonObject TestSchema() => Schema("""
        {
          "type": "object",
          "description": "How the tester checks the finished change on the running app. With an empty task list: a check of the existing behaviour when the developer only asked for a test (level none otherwise).",
          "properties": {
            "level": { "type": "string", "enum": ["ui", "api", "none"], "description": "ui: the change shows in a page (the tester drives a visible browser and may call endpoints too); api: only reachable through HTTP endpoints; none: nothing can be exercised from outside (say why in notes)." },
            "baseUrl": { "type": "string", "description": "Root URL of the app running on this machine, e.g. \"http://localhost:5000\" (localhost only)." },
            "notes": { "type": "string", "description": "What the tester must know first (menu path to the page, login, data that must exist), or why level is none." },
            "scenarios": {
              "type": "array",
              "description": "1-5 scenarios proving the request works: the main path first, then the edge cases the change handles.",
              "items": {
                "type": "object",
                "properties": {
                  "title": { "type": "string", "description": "Short name, in the developer's language." },
                  "target": { "type": "string", "description": "Page path or endpoint the scenario starts at, e.g. \"/User\" or \"POST /api/users\"." },
                  "steps": { "type": "array", "items": { "type": "string" }, "description": "What to do, with the exact element ids, field values and request bodies from the contract." },
                  "expect": { "type": "string", "description": "What must be seen when it works: text, value, status code, response field." },
                  "expectedBrowserResponses": {
                    "type": "array", "description": "UI only. Exact non-success browser responses intentionally expected by this scenario, e.g. GET /api/auth/me 401 on an anonymous page. Do not list unexpected failures.",
                    "items": { "type": "object", "properties": { "method": { "type": "string" }, "path": { "type": "string", "description": "Exact app-relative path, including query when required." }, "status": { "type": "integer", "minimum": 400, "maximum": 599 } }, "required": ["method", "path", "status"] }
                  },
                  "actor": { "type": "string", "description": "Who does the scenario: a username or a role from \"# Test accounts\" (an approver, the requester). Leave out when any login will do." }
                },
                "required": ["title", "steps", "expect"]
              }
            }
          },
          "required": ["level"]
        }
        """);

    private static JsonObject SubmitPlanSchema() =>
        Schema("""
            {
              "type": "object",
              "properties": {
                "summary": { "type": "string", "description": "One or two sentences, in the developer's language, describing what will be done." },
                "answer": { "type": "string", "description": "Complete answer for requests that need no file changes." },
                "contract": {
                  "type": "array",
                  "description": "Names shared between tasks/files that every executor must use verbatim.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "name": { "type": "string", "description": "A distinct name for this shared item, e.g. User form description input id or User DTO description property. Keep committed names unchanged." },
                      "value": { "type": "string", "description": "The exact identifier/value, e.g. \"txtDescription\", \"Description\", \"Description NVARCHAR(500) NULL\"." },
                      "note": { "type": "string" }
                    },
                    "required": ["name", "value"]
                  }
                },
                "tasks": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "id": { "type": "string", "description": "Short id: T1, T2, ..." },
                      "title": { "type": "string" },
                      "file": { "type": "string", "description": "Target file relative to the project root, or an absolute path for a file outside it (AIT asks the developer's permission before such a plan runs)." },
                      "action": { "type": "string", "enum": ["edit", "create", "delete", "move", "extract"], "description": "delete, move and extract are done by AIT without an executor; move keeps the content unchanged; extract moves C# members from file to to." },
                      "to": { "type": "string", "description": "For action move: the destination path relative to the project root; it must not exist yet. For action extract: the .cs file that receives the members (new, or already a partial part of the same class)." },
                      "members": { "type": "array", "items": { "type": "string" }, "description": "Only for action extract: names of the C# members to move (methods, properties, fields, events, nested types). All overloads of a name move together." },
                      "instruction": { "type": "string", "description": "Self-contained instruction for the executor. For delete, move and extract, a short reason is enough." },
                      "transform": {
                        "type": "object",
                        "description": "Optional single C# edit covering the entire instruction. Never combine with batch.",
                        "properties": {
                          "kind": { "type": "string", "enum": ["addProperty", "addUsing", "renameLocal", "changeNamespace"] },
                          "expected": { "type": "string", "description": "Unique complete declaration line copied from read_file, without line number or indentation. For addUsing use the first using or, if none, the first namespace/type declaration." },
                          "target": { "type": "string", "description": "DTO class name, old local variable name or old namespace. Omit for addUsing." },
                          "name": { "type": "string", "description": "New property or local name, namespace to import or new namespace." },
                          "type": { "type": "string", "description": "Only for addProperty: C# primitive keyword or its nullable form. Non-nullable string starts as string.Empty." }
                        },
                        "required": ["kind", "expected", "name"],
                        "additionalProperties": false
                      },
                      "batch": { "type": "string", "description": "Optional shared short label for 2-3 tiny independent edit/create tasks on different files in this submission. No transform or dependencies." },
                      "focus": {
                        "type": "array",
                        "description": "Line ranges of the target file around the change (needed for large files).",
                        "items": {
                          "type": "object",
                          "properties": { "startLine": { "type": "integer" }, "endLine": { "type": "integer" } },
                          "required": ["startLine", "endLine"]
                        }
                      },
                      "context": {
                        "type": "array",
                        "description": "Read-only excerpts from other files the executor must see (the files may also lie outside the project, given as absolute paths).",
                        "items": {
                          "type": "object",
                          "properties": {
                            "file": { "type": "string" },
                            "startLine": { "type": "integer" },
                            "endLine": { "type": "integer" },
                            "note": { "type": "string" }
                          },
                          "required": ["file"]
                        }
                      },
                      "dependsOn": { "type": "array", "items": { "type": "string" } }
                    },
                    "required": ["id", "title", "file", "action", "instruction"]
                  }
                }
              },
              "required": ["summary", "tasks"]
            }
            """);

    private static JsonObject Schema(string json) => (JsonObject)JsonNode.Parse(json)!;
}
