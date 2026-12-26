using System.Diagnostics;
using AIThread.Data;
using AIThread.Data.Cache;
using AIThread.Service.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Mvc;
using AIThread.UI.Models;

namespace AIThread.UI.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class HomeController(IConfiguration configuration) : Controller
{
    // Cookies are shared between localhost ports. Keep separate AIT instances independent.
    private string ModeKey => $"aithread.view.{Request.Host.Port}";

    public async Task<IActionResult> Index([FromServices] ISecurityService security, CancellationToken cancellationToken)
    {
        var mode = Request.Cookies[ModeKey];
        if (mode is not ("Basic" or "Advance"))
        {
            // Keep the familiar dashboard on installations that finished the original first-run notice.
            mode = (await security.GetStatusAsync(cancellationToken)).NoticeAcknowledgedAt is null ? "Basic" : "Advance";
            Remember(mode);
        }
        return mode == "Basic" ? BasicView() : View();
    }

    [HttpGet("/Basic")]
    public IActionResult Basic()
    {
        Remember("Basic");
        return BasicView();
    }

    private ViewResult BasicView()
    {
        var sql = configuration.GetConnectionString("Default") ?? DependencyInjection.DefaultConnectionString;
        var redis = configuration.GetConnectionString("Redis") ?? DependencyInjection.DefaultRedisConnectionString;
        ViewData["LocalDatabase"] = new SqlConnectionStringBuilder(sql).DataSource.StartsWith(@"(localdb)\", StringComparison.OrdinalIgnoreCase);
        ViewData["LocalCache"] = EmbeddedRedisServer.TryGetLoopbackPort(redis, out _);
        return View("Basic");
    }

    [HttpGet("/Advance")]
    public IActionResult Advance()
    {
        Remember("Advance");
        return View("Index");
    }

    private void Remember(string mode) => Response.Cookies.Append(ModeKey, mode, new CookieOptions
    {
        HttpOnly = true, IsEssential = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromDays(365)
    });

    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
