using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using static AIThread.Service.Interfaces.SidebarArea;
using static AIThread.Service.Interfaces.SidebarOperation;

namespace AIThread.API.Infrastructure;

// Track operations initiated from a menu as well as its background jobs. Reads and page refreshes are not work.
internal sealed class SidebarActionFilter(ISidebarActivity sidebar) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var method = context.HttpContext.Request.Method;
        var work = context.ActionDescriptor is ControllerActionDescriptor action
            && (HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method))
            ? GetWork(action.ControllerName, action.ActionName)
            : null;
        using var activity = work is { } job ? sidebar.Begin(job.Area, job.Operation) : null;
        await next();
    }

    // Reminder is automatic; Benchmark and Digest have their own service leases.
    private static (SidebarArea Area, SidebarOperation Operation)? GetWork(string controller, string action) => (controller, action) switch
    {
        ("Memories", "Decide") => (Memory, SaveReview),
        ("Memories", "Create" or "Update") => (Memory, SaveMemory),
        ("Memories", "Delete") => (Memory, DeleteMemory),
        ("Memories", "Promote") => (Memory, PromoteMemory),
        ("Memories", "Import") => (Memory, ImportMemory),
        ("Memories", "Consolidate") => (Memory, ConsolidateMemory),
        ("Memories", "StartRelabel") => (Memory, QueueRelabel),
        ("Memories", "UpdateModule") => (Memory, SaveModule),
        ("Memories", "CheckModules") => (Memory, CheckModules),
        ("Memories", "MergeModules" or "AcceptMerge") => (Memory, MergeModules),
        ("Memories", "UndoMerge") => (Memory, UndoMerge),
        ("Memories", "RejectMerge") => (Memory, RejectMerge),
        ("MemoryHistory", "Restore") => (Memory, RestoreMemory),
        ("Business", "Create" or "Update") => (BusinessMemory, SaveWiki),
        ("Business", "Delete") => (BusinessMemory, DeleteWiki),
        ("Business", "Restore") => (BusinessMemory, RestoreWiki),
        ("Business", "Preview") => (BusinessMemory, PreviewWiki),
        ("Business", "Upload") => (BusinessMemory, UploadWiki),
        ("Business", "SetDeveloper" or "UpdateSettings") => (BusinessMemory, WikiSettings),
        ("SetupAssistant", "SaveRouter") => (Setup, SetupRouter),
        ("SetupAssistant", "Preset") => (Setup, SetupPreset),
        ("SetupAssistant", "ImportProfile") => (Setup, ImportSetup),
        ("CliIntegrations", "Toggle") => (Cli, ToggleCli),
        ("Settings", "Update" or "UpdateLanguage") => (Setting, SaveSettings),
        ("Settings", "TestRouter") => (Setting, TestRouter),
        ("Settings", "ApplyClaude" or "RevertClaude" or "ApplyClaudeHooks" or "RevertClaudeHooks") => (Setting, ClaudeSettings),
        ("MemoryStorage", "Update") => (Setting, SaveStorage),
        ("MemoryStorage", "ResolveConflict") => (Setting, ResolveConflict),
        ("MemoryStorage", "Test") => (Setting, TestStorage),
        ("SkillGate", "SetDelegation") => (Setting, SaveDelegation),
        ("Projects", "SaveIngest" or "SetGit") => (Project, SaveGit),
        ("Projects", "RunIngest") => (Project, IngestCommits),
        ("Projects", "FetchGit") => (Project, FetchGit),
        ("Projects", "RefreshGit") => (Project, RefreshGit),
        ("Projects", "SaveEnvironments" or "RefreshEnvironments") => (Project, Environments),
        ("Projects", "Register" or "RegisterMany") => (Project, RegisterProject),
        ("Projects", "SetKey") => (Project, SetProjectKey),
        ("Projects", "SetCodeMap" or "ScanCodeMap") => (Project, MapCode),
        ("Projects", "Delete") => (Project, DeleteProject),
        ("Discovery", "Settings" or "Confirm" or "Change") => (Project, ConfigureIntegrations),
        ("Discovery", "Analyze") => (Project, QueueIntegrations),
        ("ProjectDatabases", "Select" or "Unselect") => (Project, SelectDatabase),
        ("ProjectDatabases", "Restore") => (Project, RestoreDatabase),
        ("Nodes", "Create" or "Update" or "SetFallbackForRole") => (Node, SaveNode),
        ("Nodes", "Delete") => (Node, DeleteNode),
        ("Nodes", "Test" or "TestBackground") => (Node, TestNode),
        ("NodeGroups", "Create" or "Update" or "Delete" or "Select") => (Node, ConfigureGroup),
        ("Skills", "UpdateSettings") => (Skill, SaveSkillSettings),
        ("Skills", "AddSource" or "Sync") => (Skill, QueueSkill),
        ("Skills", "DeleteSource") => (Skill, DeleteSkillSource),
        ("Skills", "Suggest") => (Skill, SuggestSkill),
        ("MyTasks", "Create" or "Upload") => (MyTasks, CaptureTask),
        ("MyTasks", "Status" or "Metadata") => (MyTasks, UpdateTask),
        ("MyTasks", "Settings") => (MyTasks, SaveTaskSettings),
        ("MyTasks", "Analyze") => (MyTasks, QueueAnalysis),
        ("MyTasks", "Work" or "ContinueWork") => (MyTasks, StartTask),
        _ => null
    };
}
