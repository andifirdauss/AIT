using AIThread.API;
using AIThread.Common.Localization;
using AIThread.Data;
using AIThread.Service;
using AIThread.Service.Interfaces;
using AIThread.UI.Hosting.Agent;
using Microsoft.Extensions.Logging.Console;

namespace AIThread.UI.Hosting;

// The web application, buildable more than once per process so the menu can restart it (new port, edited appsettings).
public sealed class ServerHost : IAsyncDisposable
{
    private readonly object _gate = new();
    private WebApplication? _app;
    private Task? _stopTask;

    public bool IsRunning => _app is not null;

    // Null while the server is not running.
    public IServiceProvider? Services => _app?.Services;

    // Completes when the host stops for any reason, including POST /api/system/shutdown.
    public Task Stopped { get; private set; } = Task.CompletedTask;

    // args: command-line arguments handed to the host builder. port: null keeps Kestrel's own configuration
    // (--urls, ASPNETCORE_URLS, launch profile), which is what dotnet run and Visual Studio rely on.
    public static WebApplication Build(string[] args, int? port)
    {
        var deploymentWebhook = AIThread.API.Infrastructure.DeploymentWebhook.Initialize();
        var builder = port is null
            ? WebApplication.CreateBuilder(args)
            // Installed exe: settings, wwwroot and docs sit beside the exe, whatever the working directory is.
            : WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });

        // Added before the data layer reads the connection string; environment variables and the command line still win.
        if (port is not null) builder.Configuration.AddJsonFile(AppPaths.UserSettingsFile, optional: true, reloadOnChange: false);

        if (port is not null) builder.WebHost.UseUrls($"http://localhost:{port}");

        // An exe started from a build folder (bin\Debug, e.g. the tray that aithread chat starts) has no wwwroot of its
        // own, only the manifest pointing at the project's; outside Development that manifest is not read and the pages
        // load without CSS and scripts. A published exe has wwwroot and no manifest, so this never applies there.
        if (RunsFromBuildOutput()) builder.WebHost.UseStaticWebAssets();

        // Short, readable console log (warnings without stack traces, repeats folded). Menu and tray modes write the
        // console log to a file while the process may still own a real console, so color stays off there.
        builder.Logging.AddConsole(options => options.FormatterName = ReadableConsoleFormatter.FormatterName);
        builder.Logging.AddConsoleFormatter<ReadableConsoleFormatter, ReadableConsoleFormatterOptions>(options =>
            options.UseColors = LogFile.CurrentPath is null && !Console.IsOutputRedirected);

        // Claude Code resends the whole conversation on every turn; allow large request bodies.
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 100 * 1024 * 1024);

        builder.Services.AddSingleton(deploymentWebhook);
        builder.Services.AddDataLayer(builder.Configuration);
        builder.Services.AddServiceLayer(builder.Configuration);
        builder.Services.AddControllersWithViews().AddApiControllers();
        builder.Services.AddSingleton<ICliAdapterInstaller>(_ => SkillInstaller.CurrentUser());
        builder.Services.AddHostedService<AdapterRefreshWorker>();

        var app = builder.Build();

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Home/Error");
            // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
            app.UseHsts();
        }

        // Coding agents call the proxy (/v1/*, and /v1beta/* for Gemini), Claude Code its HTTP hooks (/api/hooks/*), and
        // the planner CLI its MCP server (/mcp/*), over plain HTTP; redirecting them to HTTPS would break the connection.
        // The installed exe listens on http://localhost only, where the redirect has no port to go to and only warns.
        if (port is null)
        {
            app.UseWhen(
                context => !context.Request.Path.StartsWithSegments("/v1")
                           && !context.Request.Path.StartsWithSegments("/v1beta")
                           && !context.Request.Path.StartsWithSegments("/mcp")
                           && !context.Request.Path.StartsWithSegments("/api/hub")
                           && !context.Request.Path.StartsWithSegments("/api/hooks"),
                branch => branch.UseHttpsRedirection());
        }
        app.UseRouting();

        app.UseAuthorization();

        app.MapStaticAssets();

        app.MapControllerRoute(
            name: "default",
            pattern: "{controller=Home}/{action=Index}/{id?}")
            .WithStaticAssets();

        // The exe's menu runs without the server: it reads the language from cli.json, kept in step from here.
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            CliSettings.SaveLanguage(Lang.Current);
            Lang.Changed += CliSettings.SaveLanguage;
        });
        app.Lifetime.ApplicationStopping.Register(() => Lang.Changed -= CliSettings.SaveLanguage);

        return app;
    }

    // Returns once Kestrel is listening. Throws when the port is taken.
    public async Task StartAsync(string[] args, int? port)
    {
        if (_app is not null) throw new InvalidOperationException(Lang.T("Server sudah berjalan.", "The server is already running."));

        var app = Build(args, port);
        try
        {
            // Lock and migrate before starting workers, as the plain host does.
            await app.Services.InitializeDataLayerAsync();
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        _app = app;
        var stopped = new TaskCompletionSource();
        app.Lifetime.ApplicationStopped.Register(() => stopped.TrySetResult());
        Stopped = stopped.Task;

        // Only app.Run() reacts to IHostApplicationLifetime.StopApplication (POST /api/system/shutdown) by itself.
        app.Lifetime.ApplicationStopping.Register(() => _ = Task.Run(StopAsync));
    }

    // Graceful: running threads are cancelled and recorded, then Garnet flushes. Every caller gets the same stop,
    // so whoever asks second still waits until the host is really down.
    public Task StopAsync()
    {
        lock (_gate)
        {
            var app = _app;
            if (app is null) return _stopTask ?? Task.CompletedTask;
            _app = null;
            return _stopTask = StopCoreAsync(app);
        }
    }

    private static async Task StopCoreAsync(WebApplication app)
    {
        try { await app.StopAsync(); }
        finally { await app.DisposeAsync(); }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private static bool RunsFromBuildOutput()
    {
        var folder = AppContext.BaseDirectory;
        var name = typeof(ServerHost).Assembly.GetName().Name;
        return !Directory.Exists(Path.Combine(folder, "wwwroot")) && File.Exists(Path.Combine(folder, $"{name}.staticwebassets.runtime.json"));
    }
}
