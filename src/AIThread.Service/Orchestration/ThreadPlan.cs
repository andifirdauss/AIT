using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AIThread.Service.Orchestration;

// The planner's output, delivered through the submit_plan tool.
public sealed class ThreadPlan
{
    public string Summary { get; set; } = string.Empty;
    public string? Answer { get; set; }
    public List<ContractItem> Contract { get; set; } = [];
    public List<PlanTask> Tasks { get; set; } = [];

    [JsonIgnore]
    internal bool Direct { get; init; }

    // Only while the planner node has Auto Testing on: how the tester node can check the change on the running app.
    public TestPlan? Test { get; set; }

    // Only while the project has a unit test catalog: decisions about registered tests, new tests, or (without tasks)
    // the tests to run.
    public PlanTests? Tests { get; set; }

    // Only when the developer asked for it: commit (and push) the thread's files once the change is verified. AIT asks
    // the developer's permission first (ApprovalKind.Commit / Push).
    public PlanPublish? Publish { get; set; }

    // Filled by the validator, never by the planner: the folders outside the project root the tasks change (see
    // WorkspaceScope.TryResolveOutside). The developer allowed them before the plan was accepted; kept with the plan so a
    // retry of the thread may write there too.
    public List<string>? OutsideFolders { get; set; }

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        ReadCommentHandling = JsonCommentHandling.Skip,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    // Accepts the plan either at the root or wrapped as {"plan": {...}}.
    public static bool TryParse(string json, out ThreadPlan? plan, out string? error)
    {
        plan = null;
        error = null;
        try
        {
            var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (node is JsonObject obj && obj["plan"] is JsonObject inner && obj["tasks"] is null) node = inner;
            if (node is not JsonObject) throw new JsonException("The plan must be a JSON object.");

            plan = node.Deserialize<ThreadPlan>(JsonOptions);
            if (plan is null) throw new JsonException("Empty plan.");
            plan.Contract ??= [];
            plan.Tasks ??= [];
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    // File paths the planner copied from masked tool output: their placeholders back to the real names, so the files
    // can be checked and changed. A placeholder AIT does not know stays, and the validator reports the missing file.
    public void RestorePaths(Func<string, string> restore)
    {
        foreach (var task in Tasks)
        {
            task.File = restore(task.File);
            if (task.To is not null) task.To = restore(task.To);
            foreach (var reference in task.Context ?? []) reference.File = restore(reference.File);
        }
    }

    // For models that ignore tool calling and print the plan as text.
    public static bool TryParseFromText(string text, out ThreadPlan? plan)
    {
        plan = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return false;

        if (!TryParse(text[start..(end + 1)], out var parsed, out _) || parsed is null) return false;
        if (parsed.Tasks.Count == 0 && string.IsNullOrWhiteSpace(parsed.Answer)) return false;
        plan = parsed;
        return true;
    }
}

public sealed class PlanPublish
{
    public bool Commit { get; set; }
    public bool Push { get; set; }

    // The commit message, following the repository's convention (git_log).
    public string? Message { get; set; }

    // Only when the developer asked for a new branch: created from the current one (git switch -c) before the commit,
    // and pushed with its upstream set.
    public string? Branch { get; set; }

    // Only when the developer asked for a pull/merge request: opened after the push.
    public PlanPullRequest? PullRequest { get; set; }
}

public sealed class PlanPullRequest
{
    public string? Title { get; set; }
    public string? Body { get; set; }

    // The branch it merges into; empty = the remote's default branch.
    public string? Base { get; set; }
}

public sealed class ContractItem
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Note { get; set; }
}

// Optional fast path only. The instruction remains sufficient to execute the entire task without it.
public sealed record PlanTransform
{
    public string Kind { get; init; } = string.Empty;
    public string Expected { get; init; } = string.Empty;
    public string? Target { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Type { get; init; }

    // An unrecognized option (e.g. an initializer) must never silently become a partial edit.
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Other { get; init; }
}

public sealed class PlanTask
{
    public const string Edit = "edit";
    public const string Create = "create";
    public const string Delete = "delete";
    public const string Move = "move";
    public const string Extract = "extract";

    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string File { get; set; } = string.Empty;
    public string Action { get; set; } = Edit;

    // Destination of a move or an extract, relative to the project root.
    public string? To { get; set; }

    // Extract only: names of the C# members to move from File to To (all overloads of a name move together).
    public List<string>? Members { get; set; }

    public string Instruction { get; set; } = string.Empty;
    public PlanTransform? Transform { get; init; }
    public string? Batch { get; init; }
    public List<LineRange>? Focus { get; set; }
    public List<ContextRef>? Context { get; set; }
    public List<string>? DependsOn { get; set; }

    // Set by AIT, never by the planner: tasks of earlier batches (commit_tasks) on the same file that must end, in any
    // state, before this one starts, so two tasks never write one file at once. Unlike dependsOn, a failed one does not
    // skip this task: it is often the task that fixes it.
    public List<string>? After { get; set; }

    [JsonIgnore]
    public bool IsCreate => string.Equals(Action, Create, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsDelete => string.Equals(Action, Delete, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsMove => string.Equals(Action, Move, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsExtract => string.Equals(Action, Extract, StringComparison.OrdinalIgnoreCase);

    // Delete, move and extract are done by AIThread itself; no executor model is involved.
    [JsonIgnore]
    public bool IsFileOperation => IsDelete || IsMove || IsExtract;

    // The file as shown to people and models: "a.cs → b.cs" for a move or an extract.
    [JsonIgnore]
    public string Target => (IsMove || IsExtract) && !string.IsNullOrWhiteSpace(To) ? $"{File} → {To}" : File;
}

// The planner's picture of how the finished change shows from outside: in pages (ui: the tester drives a visible
// browser and may call endpoints too), only through HTTP endpoints (api), or not at all (none, with the reason in Notes).
public sealed class TestPlan
{
    public const string Ui = "ui";
    public const string Api = "api";
    public const string None = "none";

    public string Level { get; set; } = None;

    // Root of the app running on this machine, e.g. "http://localhost:5000". Loopback only (TestUrls).
    public string? BaseUrl { get; set; }

    // What the tester must know first (menu path, login, data that must exist), or why nothing can be tested.
    public string? Notes { get; set; }

    public List<TestScenario> Scenarios { get; set; } = [];

    [JsonIgnore]
    public bool IsRunnable => Level is Ui or Api;
}

public sealed class TestScenario
{
    public string Title { get; set; } = string.Empty;

    // Page path or endpoint the scenario starts at: "/User", "POST /api/users".
    public string? Target { get; set; }

    public List<string> Steps { get; set; } = [];
    public string Expect { get; set; } = string.Empty;

    public List<ExpectedBrowserResponse>? ExpectedBrowserResponses { get; set; }

    // The test account (username) or the role of one that does the scenario, from "# Test accounts"; null: any login.
    public string? Actor { get; set; }

    // What the step does in a flow (submit, approve, reject, edit, ...); set by the tester's follow-up suggestions.
    public string? Action { get; set; }
}

public sealed record ExpectedBrowserResponse(string Method, string Path, int Status);

// The unit test part of a plan. A registered test the change concerns is kept unless a decision says otherwise.
public sealed class PlanTests
{
    public const string Keep = "keep";
    public const string Update = "update";
    public const string Obsolete = "obsolete";
    public const string All = "all";

    public List<PlanTestDecision> Decisions { get; set; } = [];
    public List<PlanNewTest> New { get; set; } = [];

    // Only with an empty task list: the test numbers to run, or "all".
    public List<string> Run { get; set; } = [];

    [JsonIgnore]
    public bool IsEmpty => Decisions.Count == 0 && New.Count == 0 && Run.Count == 0;

    public PlanTestDecision? DecisionFor(string number) =>
        Decisions.FirstOrDefault(d => string.Equals(d.Test, number, StringComparison.OrdinalIgnoreCase));
}

public sealed class PlanTestDecision
{
    // The test's number, e.g. "UT-0012".
    public string Test { get; set; } = string.Empty;

    // keep | update | obsolete
    public string Decision { get; set; } = PlanTests.Keep;
    public string? Reason { get; set; }
}

// A test the plan adds. Name is the test as it appears in the code: the method name, or the it()/test() title.
public sealed class PlanNewTest
{
    public string Title { get; set; } = string.Empty;
    public string? Purpose { get; set; }
    public string Scenario { get; set; } = string.Empty;
    public string File { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<string>? Targets { get; set; }

    // database | network | config
    public List<string>? Requires { get; set; }
}

public sealed class LineRange
{
    public int StartLine { get; set; }
    public int EndLine { get; set; }
}

public sealed class ContextRef
{
    public string File { get; set; } = string.Empty;
    public int? StartLine { get; set; }
    public int? EndLine { get; set; }
    public string? Note { get; set; }
}
