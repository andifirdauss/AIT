using System.Net;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AIThread.API.Infrastructure;

internal abstract class LocalOnlyAttribute : Attribute, IResourceFilter
{
    protected abstract string DeniedMessage { get; }

    internal static bool Allowed(HttpContext http)
    {
        var request = http.Request;
        var origin = $"{request.Scheme}://{request.Host}";
        return http.Connection.RemoteIpAddress is { } address &&
            IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address) &&
            Uri.TryCreate(origin, UriKind.Absolute, out var host) && host.IsLoopback &&
            (request.Headers.Origin.Count == 0 || string.Equals(request.Headers.Origin, origin, StringComparison.OrdinalIgnoreCase)) &&
            (!request.Headers.TryGetValue("Sec-Fetch-Site", out var site) || site.ToString() is "same-origin" or "none");
    }

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (Allowed(context.HttpContext)) return;

        context.Result = new ObjectResult(ApiResponse<object>.Fail(DeniedMessage))
        { StatusCode = StatusCodes.Status403Forbidden };
    }

    public void OnResourceExecuted(ResourceExecutedContext context) { }
}

internal sealed class ProgressLocalAttribute : LocalOnlyAttribute
{
    protected override string DeniedMessage => Lang.T("Progres CLI hanya tersedia di komputer ini.", "CLI progress is only available on this computer.");
}

internal sealed class MyTasksLocalAttribute : LocalOnlyAttribute
{
    protected override string DeniedMessage => Lang.T("Tugas pribadi hanya tersedia di komputer ini.", "Personal tasks are only available on this computer.");
}

internal sealed class PromptTraceLocalAttribute : LocalOnlyAttribute
{
    protected override string DeniedMessage => Lang.T("Rekaman prompt hanya tersedia di komputer ini.", "Prompt trace is only available on this computer.");
}

internal sealed class CliDelegationLocalAttribute : LocalOnlyAttribute
{
    protected override string DeniedMessage => Lang.T("Delegasi CLI hanya tersedia di komputer ini.", "CLI delegation is only available on this computer.");
}
