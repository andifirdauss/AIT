using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AIThread.API.Infrastructure;

// Track operations initiated from a menu as well as its background jobs. Reads and page refreshes are not work.
internal sealed class SidebarActionFilter(ISidebarActivity sidebar) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var method = context.HttpContext.Request.Method;
        var area = HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method)
            ? (context.ActionDescriptor as ControllerActionDescriptor)?.ControllerName switch
            {
                "SetupAssistant" => SidebarArea.Setup,
                "CliIntegrations" => SidebarArea.Cli,
                "Settings" or "MemoryStorage" or "SkillGate" => SidebarArea.Setting,
                "Projects" or "Discovery" or "ProjectDatabases" or "TechnicalMemory" => SidebarArea.Project,
                "Memories" or "MemoryHistory" or "KnowledgeInbox" => SidebarArea.Memory,
                "Business" => SidebarArea.BusinessMemory,
                "Nodes" or "NodeGroups" => SidebarArea.Node,
                "Skills" => SidebarArea.Skill,
                "MyTasks" => SidebarArea.MyTasks,
                _ => SidebarArea.None
            }
            : SidebarArea.None;
        using var activity = area == SidebarArea.None ? null : sidebar.Begin(area);
        await next();
    }
}
